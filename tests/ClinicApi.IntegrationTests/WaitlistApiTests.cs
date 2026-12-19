using System.Diagnostics;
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
        await ClearOutboxAsync();

        // Arrange
        var seeded = await SeedAsync(patientCount: 2);
        foreach (var patientId in seeded.PatientIds)
        {
            var joined = await _factory.CreatePatientClient(patientId).PostAsJsonAsync(
                "/v1/waitlist",
                new { patientId, doctorId = seeded.DoctorId });
            Assert.Equal(HttpStatusCode.Created, joined.StatusCode);
        }

        var patientClient = _factory.CreatePatientClient(seeded.PatientIds[0]);
        using var bookingRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/bookings")
        {
            Content = JsonContent.Create(new { slotId = seeded.SlotId, patientId = seeded.PatientIds[0] }),
        };
        bookingRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var booked = await patientClient.SendAsync(bookingRequest);
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var bookingId = (await booked.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetGuid();

        // Act
        const string traceParent = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01";
        using var cancelRequest = new HttpRequestMessage(HttpMethod.Delete, $"/v1/bookings/{bookingId}");
        cancelRequest.Headers.Add("traceparent", traceParent);
        var cancelled = await patientClient.SendAsync(cancelRequest);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.False(await db.Bookings.AnyAsync(booking => booking.Id == bookingId));
            Assert.False((await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotId)).IsBooked);
            var messages = await db.OutboxMessages
                .Where(message => message.ProcessedAtUtc == null)
                .ToListAsync();
            Assert.Equal(2, messages.Count);
            Assert.All(messages, message => Assert.Equal(traceParent, message.TraceParent));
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
        Assert.All(sender.TraceIds, traceId => Assert.Equal("4bf92f3577b34da6a3ce929d0e0e4736", traceId));
        Assert.All(sender.ParentSpanIds, spanId => Assert.Equal("00f067aa0ba902b7", spanId));
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.Equal(0, await db.OutboxMessages.CountAsync(message => message.ProcessedAtUtc == null));
        }
    }

    [Fact]
    public async Task PoisonMessage_IsParkedInDeadLetterAndCanBeReplayed()
    {
        await ClearOutboxAsync();

        // Arrange
        var seeded = await SeedAsync(patientCount: 1);
        const string traceParent = "00-11111111111111111111111111111111-2222222222222222-01";
        var payload = JsonSerializer.Serialize(
            new WaitlistNotification(
                seeded.PatientIds[0],
                $"{seeded.PatientIds[0]:N}@example.test",
                "Patient",
                "Dr Test",
                DateTime.UtcNow.AddDays(1)),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.OutboxMessages.Add(new OutboxMessage(
                ClinicId.New(), "waitlist.slot_opened", payload, DateTime.UtcNow, traceParent));
            await db.SaveChangesAsync();
        }

        var failing = new FailingSender();
        using var scopeA = _factory.CreateScope();
        var outbox = new WaitlistOutbox(
            scopeA.ServiceProvider.GetRequiredService<ClinicDbContext>(),
            failing,
            Config(batchSize: 1, maxAttempts: 2));

        // Act: two failures park the row
        Assert.Equal(0, await outbox.DispatchOnceAsync(CancellationToken.None));
        Assert.Equal(0, await outbox.DispatchOnceAsync(CancellationToken.None));

        // Assert dead letter exists and outbox is empty
        Guid deadLetterId;
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.Equal(0, await db.OutboxMessages.CountAsync());
            var deadLetter = await db.OutboxDeadLetters.SingleAsync();
            deadLetterId = deadLetter.Id;
            Assert.Equal(2, deadLetter.Attempts);
            Assert.Contains("smtp down", deadLetter.LastError);
            Assert.Equal(traceParent, deadLetter.TraceParent);
        }

        // Act: replay moves it back to the outbox
        Assert.True(await outbox.ReplayAsync(deadLetterId, CancellationToken.None));

        // Assert replayed row and successful dispatch
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.Equal(0, await db.OutboxDeadLetters.CountAsync());
            var replayed = await db.OutboxMessages.SingleAsync();
            Assert.Equal(0, replayed.Attempts);
            Assert.Equal(traceParent, replayed.TraceParent);
        }

        var sender = new RecordingSender();
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var replayOutbox = new WaitlistOutbox(db, sender, Config(batchSize: 1));
            Assert.Equal(1, await replayOutbox.DispatchOnceAsync(CancellationToken.None));
        }
        Assert.Single(sender.Notifications);
        Assert.False(await outbox.ReplayAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task LagSeconds_ReportsAgeOfOldestPendingMessage()
    {
        await ClearOutboxAsync();

        // Arrange
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        db.OutboxMessages.Add(new OutboxMessage(
            ClinicId.New(), "waitlist.slot_opened", "{}", DateTime.UtcNow.AddMinutes(-5)));
        await db.SaveChangesAsync();
        var outbox = new WaitlistOutbox(db, new RecordingSender(), Config(batchSize: 1));

        // Act
        var lag = await outbox.GetLagSecondsAsync(CancellationToken.None);

        // Assert
        Assert.InRange(lag, 280, 360);
    }

    [Fact]
    public async Task PausedDispatcher_AfterLeaseExpiry_CannotMarkProcessedWithStaleToken()
    {
        await ClearOutboxAsync();

        // Arrange
        var seeded = await SeedAsync(patientCount: 1);
        var payload = JsonSerializer.Serialize(
            new WaitlistNotification(
                seeded.PatientIds[0],
                $"{seeded.PatientIds[0]:N}@example.test",
                "Patient",
                "Dr Test",
                DateTime.UtcNow.AddDays(1)),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.OutboxMessages.Add(new OutboxMessage(ClinicId.New(), "waitlist.slot_opened", payload, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        var sender = new RecordingSender();
        using var firstScope = _factory.CreateScope();
        var firstDb = firstScope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var paused = new WaitlistOutbox(firstDb, sender, Config(batchSize: 1, leaseSeconds: 1));
        var claimed = await paused.ClaimAsync(Guid.NewGuid(), CancellationToken.None);
        Assert.Single(claimed);
        var staleToken = claimed[0].LeaseToken!.Value;

        using (var earlyScope = _factory.CreateScope())
        {
            var early = new WaitlistOutbox(
                earlyScope.ServiceProvider.GetRequiredService<ClinicDbContext>(),
                sender,
                Config(batchSize: 1, leaseSeconds: 1));
            Assert.Empty(await early.ClaimAsync(Guid.NewGuid(), CancellationToken.None));
        }

        await Task.Delay(TimeSpan.FromMilliseconds(1200));

        using var secondScope = _factory.CreateScope();
        var fresh = new WaitlistOutbox(
            secondScope.ServiceProvider.GetRequiredService<ClinicDbContext>(),
            sender,
            Config(batchSize: 1, leaseSeconds: 10));
        var reclaimed = await fresh.ClaimAsync(Guid.NewGuid(), CancellationToken.None);

        // Act
        var staleWrite = await paused.TryMarkProcessedAsync(claimed[0].Id, staleToken, CancellationToken.None);
        var freshWrite = await fresh.TryMarkProcessedAsync(reclaimed[0].Id, reclaimed[0].LeaseToken!.Value, CancellationToken.None);

        // Assert
        Assert.Single(reclaimed);
        Assert.NotEqual(staleToken, reclaimed[0].LeaseToken!.Value);
        Assert.False(staleWrite);
        Assert.True(freshWrite);
        using var verifyScope = _factory.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var row = await verifyDb.OutboxMessages.SingleAsync(message => message.Id == claimed[0].Id);
        Assert.NotNull(row.ProcessedAtUtc);
        Assert.Equal(1, row.Attempts);
    }

    [Fact]
    public async Task CompetingDispatchers_ClaimDistinctOutboxRowsWithoutDuplicates()
    {
        await ClearOutboxAsync();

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

    private async Task ClearOutboxAsync()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        await db.Database.ExecuteSqlRawAsync(
            """DELETE FROM "OutboxMessages"; DELETE FROM "OutboxDeadLetters";""");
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

    private static IConfiguration Config(int batchSize, int leaseSeconds = 30, int maxAttempts = 5) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Outbox:BatchSize"] = batchSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Outbox:LeaseSeconds"] = leaseSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Outbox:MaxAttempts"] = maxAttempts.ToString(System.Globalization.CultureInfo.InvariantCulture),
            })
            .Build();

    private sealed class RecordingSender : INotificationSender
    {
        public List<WaitlistNotification> Notifications { get; } = [];
        public List<string?> TraceIds { get; } = [];
        public List<string?> ParentSpanIds { get; } = [];

        public Task SendAsync(WaitlistNotification notification, CancellationToken ct)
        {
            Notifications.Add(notification);
            TraceIds.Add(Activity.Current?.TraceId.ToString());
            ParentSpanIds.Add(Activity.Current?.ParentSpanId.ToString());
            return Task.CompletedTask;
        }
    }

    private sealed class FailingSender : INotificationSender
    {
        public Task SendAsync(WaitlistNotification notification, CancellationToken ct) =>
            throw new InvalidOperationException("smtp down");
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
