using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Waitlist;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class WaitlistApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public WaitlistApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task CancelBooking_CreatesOutboxMessagesAtomicallyAndDispatchSendsThem()
    {
        // Arrange
        var seeded = await SeedAsync(patientCount: 2);
        var client = _factory.CreateClient();
        foreach (var patientId in seeded.PatientIds)
        {
            var joined = await client.PostAsJsonAsync(
                "/v1/waitlist",
                new { patientId, doctorId = seeded.DoctorId });
            Assert.Equal(HttpStatusCode.Created, joined.StatusCode);
        }

        using var bookingRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/bookings")
        {
            Content = JsonContent.Create(new { slotId = seeded.SlotId, patientId = seeded.PatientIds[0] }),
        };
        bookingRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var booked = await client.SendAsync(bookingRequest);
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var bookingId = (await booked.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetGuid();

        // Act
        var cancelled = await client.DeleteAsync($"/v1/bookings/{bookingId}");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.False(await db.Bookings.AnyAsync(booking => booking.Id == bookingId));
            Assert.False((await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotId)).IsBooked);
            Assert.Equal(2, await db.OutboxMessages.CountAsync(message => message.ProcessedAtUtc == null));
        }

        var sender = new RecordingSender();
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var outbox = new WaitlistOutbox(db, sender, Config(batchSize: 10));
            Assert.Equal(2, await outbox.DispatchOnceAsync(CancellationToken.None));
        }

        Assert.Equal(2, sender.Notifications.Count);
        Assert.Equal(
            seeded.PatientIds.Select(id => $"{id:N}@example.test").Order(),
            sender.Notifications.Select(notification => notification.Email).Order());
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.Equal(0, await db.OutboxMessages.CountAsync(message => message.ProcessedAtUtc == null));
        }
    }

    [Fact]
    public async Task CompetingDispatchers_ClaimDistinctOutboxRowsWithoutDuplicates()
    {
        // Arrange
        var seeded = await SeedAsync(patientCount: 2);
        var payloads = seeded.PatientIds.Select(patientId => JsonSerializer.Serialize(
            new WaitlistNotification(
                patientId,
                $"{patientId:N}@example.test",
                "Patient",
                "Dr Test",
                DateTime.UtcNow.AddDays(1)),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))).ToList();
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            foreach (var payload in payloads)
            {
                db.OutboxMessages.Add(new OutboxMessage(ClinicId.New(), "waitlist.slot_opened", payload, DateTime.UtcNow));
            }
            await db.SaveChangesAsync();
        }

        var sender = new BarrierSender(expected: 2);
        using var firstScope = _factory.CreateScope();
        using var secondScope = _factory.CreateScope();
        var first = new WaitlistOutbox(
            firstScope.ServiceProvider.GetRequiredService<ClinicDbContext>(), sender, Config(batchSize: 1));
        var second = new WaitlistOutbox(
            secondScope.ServiceProvider.GetRequiredService<ClinicDbContext>(), sender, Config(batchSize: 1));

        // Act
        var results = await Task.WhenAll(
                first.DispatchOnceAsync(CancellationToken.None),
                second.DispatchOnceAsync(CancellationToken.None))
            .WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        Assert.Equal(2, results.Sum());
        Assert.Equal(2, sender.Notifications.Count);
        Assert.Equal(2, sender.Notifications.Select(notification => notification.Email).Distinct().Count());
        using var verifyScope = _factory.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.Equal(0, await verifyDb.OutboxMessages.CountAsync(message => message.ProcessedAtUtc == null));
    }

    private async Task<Seeded> SeedAsync(int patientCount)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var doctorId = ClinicId.New();
        var slotId = ClinicId.New();
        var patientIds = Enumerable.Range(0, patientCount).Select(_ => ClinicId.New()).ToList();

        db.Doctors.Add(new Doctor(doctorId, "Dr Test"));
        foreach (var patientId in patientIds)
            db.Patients.Add(new Patient(patientId, "Patient", $"{patientId:N}@example.test"));
        db.Slots.Add(new Slot(slotId, doctorId, DateTime.UtcNow.AddDays(2), false));
        await db.SaveChangesAsync();
        return new Seeded(doctorId, slotId, patientIds);
    }

    private static IConfiguration Config(int batchSize) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Outbox:BatchSize"] = batchSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
            })
            .Build();

    private sealed class RecordingSender : INotificationSender
    {
        public List<WaitlistNotification> Notifications { get; } = [];

        public Task SendAsync(WaitlistNotification notification, CancellationToken ct)
        {
            Notifications.Add(notification);
            return Task.CompletedTask;
        }
    }

    private sealed class BarrierSender(int expected) : INotificationSender
    {
        private readonly TaskCompletionSource _allStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _started;

        public List<WaitlistNotification> Notifications { get; } = [];

        public async Task SendAsync(WaitlistNotification notification, CancellationToken ct)
        {
            lock (Notifications)
                Notifications.Add(notification);
            if (Interlocked.Increment(ref _started) == expected)
                _allStarted.TrySetResult();
            await _allStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        }
    }

    private sealed record Seeded(Guid DoctorId, Guid SlotId, IReadOnlyList<Guid> PatientIds);
}
