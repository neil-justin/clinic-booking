using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class ReplicaTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public ReplicaTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Booking_WrittenOnOneInstance_IsReadThroughAnother()
    {
        var seeded = await SeedAsync();
        using var firstHost = _factory.CreateHost("Testing");
        using var secondHost = _factory.CreateHost("Testing");
        var writer = firstHost.CreateClient().AsPatient(seeded.PatientId);
        var reader = secondHost.CreateClient().AsPatient(seeded.PatientId);

        var created = await PostBookingAsync(writer, seeded, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var bookingId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var fetched = await reader.GetAsync($"/v1/bookings/{bookingId}");

        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
        var body = await fetched.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(bookingId, body.GetProperty("id").GetGuid());
        Assert.Equal(seeded.SlotId, body.GetProperty("slotId").GetGuid());
        Assert.Equal(seeded.PatientId, body.GetProperty("patientId").GetGuid());
    }

    [Fact]
    public async Task IdempotentBookingReplay_WorksAcrossInstances()
    {
        var seeded = await SeedAsync();
        using var firstHost = _factory.CreateHost("Testing");
        using var secondHost = _factory.CreateHost("Testing");
        var writer = firstHost.CreateClient().AsPatient(seeded.PatientId);
        var retry = secondHost.CreateClient().AsPatient(seeded.PatientId);
        var key = Guid.NewGuid().ToString();

        var created = await PostBookingAsync(writer, seeded, key);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var bookingId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var replayed = await PostBookingAsync(retry, seeded, key);

        Assert.Equal(HttpStatusCode.Created, replayed.StatusCode);
        var replayBody = await replayed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(bookingId, replayBody.GetProperty("id").GetGuid());
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.Equal(1, await db.Bookings.CountAsync(booking => booking.SlotId == seeded.SlotId));
    }

    private async Task<Seeded> SeedAsync()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var doctorId = ClinicId.New();
        var patientId = ClinicId.New();
        var slotId = ClinicId.New();
        db.Doctors.Add(new Doctor(doctorId, "Dr Replica"));
        db.Patients.Add(new Patient(patientId, "Replica Patient", $"{patientId:N}@example.test"));
        db.Slots.Add(new Slot(
            slotId,
            doctorId,
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)).ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc),
            false));
        await db.SaveChangesAsync();
        return new Seeded(patientId, slotId);
    }

    private static Task<HttpResponseMessage> PostBookingAsync(HttpClient client, Seeded seeded, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/bookings")
        {
            Content = JsonContent.Create(new { slotId = seeded.SlotId, patientId = seeded.PatientId }),
        };
        request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    private sealed record Seeded(Guid PatientId, Guid SlotId);
}
