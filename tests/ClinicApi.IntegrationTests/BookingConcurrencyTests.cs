using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class BookingConcurrencyTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public BookingConcurrencyTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task ConcurrentBookings_OnlyOneSucceeds()
    {
        var seeded = await SeedAsync(slotCount: 1, patientCount: 2);
        var slotId = seeded.SlotIds[0];
        var first = _factory.CreatePatientClient(seeded.PatientIds[0]);
        var second = _factory.CreatePatientClient(seeded.PatientIds[1]);

        var responses = await Task.WhenAll(
            PostBookingAsync(first, slotId, seeded.PatientIds[0]),
            PostBookingAsync(second, slotId, seeded.PatientIds[1]));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        var conflict = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("slot_unavailable", await ProblemCode(conflict));
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.Equal(1, await db.Bookings.CountAsync(booking => booking.SlotId == slotId));
        Assert.True((await db.Slots.SingleAsync(slot => slot.Id == slotId)).IsBooked);
    }

    [Fact]
    public async Task Reschedule_WithCurrentIfMatch_MovesBookingAndIncrementsVersion()
    {
        var seeded = await SeedAsync(slotCount: 3, patientCount: 1);
        var patient = _factory.CreatePatientClient(seeded.PatientIds[0]);
        var created = await PostBookingAsync(patient, seeded.SlotIds[0], seeded.PatientIds[0]);
        created.EnsureSuccessStatusCode();
        var bookingId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var etag = created.Headers.GetValues("ETag").Single();

        var staleEtag = etag;
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/v1/bookings/{bookingId}")
        {
            Content = JsonContent.Create(new { slotId = seeded.SlotIds[1] }),
        };
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        request.WithPatient(seeded.PatientIds[0]);
        var moved = await _factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        var newEtag = moved.Headers.GetValues("ETag").Single();
        Assert.NotEqual(etag, newEtag);
        var body = await moved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(seeded.SlotIds[1], body.GetProperty("slotId").GetGuid());

        using var stale = new HttpRequestMessage(HttpMethod.Patch, $"/v1/bookings/{bookingId}")
        {
            Content = JsonContent.Create(new { slotId = seeded.SlotIds[2] }),
        };
        stale.Headers.TryAddWithoutValidation("If-Match", staleEtag);
        stale.WithPatient(seeded.PatientIds[0]);
        var rejected = await _factory.CreateClient().SendAsync(stale);
        Assert.Equal(HttpStatusCode.PreconditionFailed, rejected.StatusCode);
        Assert.Equal("version_mismatch", await ProblemCode(rejected));

        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var booking = await db.Bookings.AsNoTracking().SingleAsync(booking => booking.Id == bookingId);
        Assert.Equal(seeded.SlotIds[1], booking.SlotId);
        Assert.Equal(2, booking.Version);
        Assert.False((await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotIds[0])).IsBooked);
        Assert.True((await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotIds[1])).IsBooked);
        Assert.False((await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotIds[2])).IsBooked);
        Assert.True(await db.AuditLogs.AnyAsync(entry =>
            entry.Action == "booking.rescheduled" && entry.ResourceId == bookingId));
    }

    [Fact]
    public async Task Reschedule_ToBookedSlot_ReturnsConflictAndKeepsOriginalBooking()
    {
        var seeded = await SeedAsync(slotCount: 2, patientCount: 2);
        var first = _factory.CreatePatientClient(seeded.PatientIds[0]);
        var second = _factory.CreatePatientClient(seeded.PatientIds[1]);
        var created = await PostBookingAsync(first, seeded.SlotIds[0], seeded.PatientIds[0]);
        created.EnsureSuccessStatusCode();
        var bookingId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var etag = created.Headers.GetValues("ETag").Single();
        Assert.Equal(
            HttpStatusCode.Created,
            (await PostBookingAsync(second, seeded.SlotIds[1], seeded.PatientIds[1])).StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/v1/bookings/{bookingId}")
        {
            Content = JsonContent.Create(new { slotId = seeded.SlotIds[1] }),
        };
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        request.WithPatient(seeded.PatientIds[0]);
        var response = await _factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("slot_unavailable", await ProblemCode(response));
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var booking = await db.Bookings.AsNoTracking().SingleAsync(booking => booking.Id == bookingId);
        Assert.Equal(seeded.SlotIds[0], booking.SlotId);
        Assert.Equal(1, booking.Version);
        Assert.True((await db.Slots.SingleAsync(slot => slot.Id == seeded.SlotIds[0])).IsBooked);
    }

    [Fact]
    public async Task Reschedule_WithoutIfMatch_ReturnsPreconditionRequired()
    {
        var seeded = await SeedAsync(slotCount: 2, patientCount: 1);
        var patient = _factory.CreatePatientClient(seeded.PatientIds[0]);
        var created = await PostBookingAsync(patient, seeded.SlotIds[0], seeded.PatientIds[0]);
        created.EnsureSuccessStatusCode();
        var bookingId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/v1/bookings/{bookingId}")
        {
            Content = JsonContent.Create(new { slotId = seeded.SlotIds[1] }),
        };
        request.WithPatient(seeded.PatientIds[0]);
        var response = await _factory.CreateClient().SendAsync(request);

        Assert.Equal((HttpStatusCode)428, response.StatusCode);
        Assert.Equal("precondition_required", await ProblemCode(response));
    }

    private static Task<HttpResponseMessage> PostBookingAsync(HttpClient client, Guid slotId, Guid patientId)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/bookings")
        {
            Content = JsonContent.Create(new { slotId, patientId }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private async Task<Seeded> SeedAsync(int slotCount, int patientCount)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var doctorId = ClinicId.New();
        var slotIds = new List<Guid>();
        var patientIds = new List<Guid>();
        db.Doctors.Add(new Doctor(doctorId, "Dr Concurrency"));
        var start = DateTime.UtcNow.AddDays(30);
        for (var i = 0; i < slotCount; i++)
        {
            var slotId = ClinicId.New();
            slotIds.Add(slotId);
            db.Slots.Add(new Slot(slotId, doctorId, start.AddMinutes(i * 30), false));
        }
        for (var i = 0; i < patientCount; i++)
        {
            var patientId = ClinicId.New();
            patientIds.Add(patientId);
            db.Patients.Add(new Patient(patientId, $"Patient {i}", $"{patientId:N}@example.test"));
        }
        await db.SaveChangesAsync();
        return new Seeded(patientIds, slotIds);
    }

    private sealed record Seeded(IReadOnlyList<Guid> PatientIds, IReadOnlyList<Guid> SlotIds);
}
