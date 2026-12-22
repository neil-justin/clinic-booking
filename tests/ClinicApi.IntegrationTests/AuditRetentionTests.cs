using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ClinicApi.IntegrationTests;

public class AuditRetentionTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public AuditRetentionTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task BookingLifecycle_WritesAuditRowsForCreateViewAndCancel()
    {
        var seeded = await SeedBookingAsync();
        var patient = _factory.CreatePatientClient(seeded.PatientId);

        using var bookingRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/bookings")
        {
            Content = JsonContent.Create(new { slotId = seeded.SlotId, patientId = seeded.PatientId }),
        };
        bookingRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var created = await patient.SendAsync(bookingRequest);
        created.EnsureSuccessStatusCode();
        var bookingId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await patient.GetAsync($"/v1/bookings/{bookingId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await patient.DeleteAsync($"/v1/bookings/{bookingId}")).StatusCode);

        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var rows = await db.AuditLogs.AsNoTracking()
            .Where(entry => entry.PatientId == seeded.PatientId && entry.ResourceId == bookingId)
            .ToListAsync();

        Assert.Contains(rows, entry => entry.Action == "booking.created");
        Assert.Contains(rows, entry => entry.Action == "booking.viewed");
        Assert.Contains(rows, entry => entry.Action == "booking.cancelled");
        Assert.All(rows, entry =>
        {
            Assert.Equal("patient", entry.ActorRole);
            Assert.NotNull(entry.ActorId);
            Assert.Equal("Booking", entry.ResourceType);
            Assert.NotNull(entry.CorrelationId);
        });
        var createdRow = rows.Single(entry => entry.Action == "booking.created");
        Assert.DoesNotContain("@example.test", createdRow.Details);
        Assert.Contains(seeded.SlotId.ToString(), createdRow.Details);
    }

    [Fact]
    public async Task WaitlistJoin_WritesAuditRow()
    {
        var seeded = await SeedBookingAsync();
        var patient = _factory.CreatePatientClient(seeded.PatientId);

        var joined = await patient.PostAsJsonAsync(
            "/v1/waitlist", new { patientId = seeded.PatientId, doctorId = seeded.DoctorId });
        joined.EnsureSuccessStatusCode();
        var entryId = (await joined.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var row = await db.AuditLogs.AsNoTracking()
            .SingleAsync(entry => entry.PatientId == seeded.PatientId && entry.ResourceId == entryId);

        Assert.Equal("waitlist.joined", row.Action);
        Assert.Equal("WaitlistEntry", row.ResourceType);
        Assert.Equal("patient", row.ActorRole);
        Assert.NotNull(row.ActorId);
    }

    [Fact]
    public async Task AuditLog_RejectsUpdateAndDelete()
    {
        var id = ClinicId.New();
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        db.AuditLogs.Add(new AuditLog(
            id, DateTime.UtcNow, null, "system", "test.event", "Test", null, null, null, null));
        await db.SaveChangesAsync();

        var update = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync(
                """UPDATE "AuditLogs" SET "Action" = 'tampered' WHERE "Id" = {0}""", id));
        var delete = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("""DELETE FROM "AuditLogs" WHERE "Id" = {0}""", id));

        Assert.Contains("append-only", update.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("append-only", delete.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RetentionPurge_QueuesBookingArchiveAndRemovesStaleRows()
    {
        var now = DateTime.UtcNow;
        var doctorId = ClinicId.New();
        var patientId = ClinicId.New();
        var oldSlotId = ClinicId.New();
        var recentSlotId = ClinicId.New();
        var oldBookingId = ClinicId.New();
        var recentBookingId = ClinicId.New();
        var oldWaitlistId = ClinicId.New();
        var recentWaitlistId = ClinicId.New();
        var oldOutboxId = ClinicId.New();
        var pendingOutboxId = ClinicId.New();
        var recentOutboxId = ClinicId.New();
        var oldSlotStart = now.AddDays(-400);
        var recentSlotStart = now.AddDays(10);

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            await BookingPartitions.EnsureMonthAsync(db, oldSlotStart);
            db.Doctors.Add(new Doctor(doctorId, "Dr Retention"));
            db.Patients.Add(new Patient(patientId, "Retention Test", $"{patientId:N}@example.test"));
            db.Slots.Add(new Slot(oldSlotId, doctorId, oldSlotStart, true));
            db.Slots.Add(new Slot(recentSlotId, doctorId, recentSlotStart, true));
            db.Bookings.Add(new Booking(oldBookingId, oldSlotId, patientId, now.AddDays(-400), oldSlotStart));
            db.Bookings.Add(new Booking(recentBookingId, recentSlotId, patientId, now.AddDays(-1), recentSlotStart));
            db.Waitlist.Add(new WaitlistEntry(oldWaitlistId, patientId, doctorId, now.AddDays(-31)));
            db.Waitlist.Add(new WaitlistEntry(recentWaitlistId, patientId, doctorId, now.AddDays(-1)));
            db.OutboxMessages.Add(new OutboxMessage(
                oldOutboxId, "waitlist.slot_opened", "{}", now.AddDays(-9))
            {
                ProcessedAtUtc = now.AddDays(-8),
            });
            db.OutboxMessages.Add(new OutboxMessage(
                pendingOutboxId, "waitlist.slot_opened", "{}", now.AddDays(-9)));
            db.OutboxMessages.Add(new OutboxMessage(
                recentOutboxId, "waitlist.slot_opened", "{}", now.AddDays(-2))
            {
                ProcessedAtUtc = now.AddDays(-1),
            });
            await db.SaveChangesAsync();
        }

        RetentionPurgeResult result;
        using (var scope = _factory.CreateScope())
        {
            var purge = scope.ServiceProvider.GetRequiredService<RetentionPurge>();
            result = await purge.PurgeAsync(CancellationToken.None);
        }

        Assert.Equal(1, result.WaitlistEntries);
        Assert.Equal(1, result.BookingArchiveJobs);
        Assert.Equal(1, result.ProcessedOutboxMessages);

        using (var scope = _factory.CreateScope())
        {
            var archive = scope.ServiceProvider.GetRequiredService<BookingArchive>();
            while (await archive.ProcessNextBatchAsync(CancellationToken.None) is not null)
            {
            }
        }

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.False(await db.Waitlist.AnyAsync(entry => entry.Id == oldWaitlistId));
            Assert.True(await db.Waitlist.AnyAsync(entry => entry.Id == recentWaitlistId));
            Assert.False(await db.Bookings.AnyAsync(booking => booking.Id == oldBookingId));
            Assert.True(await db.Bookings.AnyAsync(booking => booking.Id == recentBookingId));
            Assert.True(await db.BookingsArchive.AnyAsync(booking => booking.Id == oldBookingId));
            Assert.False(await db.OutboxMessages.AnyAsync(message => message.Id == oldOutboxId));
            Assert.True(await db.OutboxMessages.AnyAsync(message => message.Id == pendingOutboxId));
            Assert.True(await db.OutboxMessages.AnyAsync(message => message.Id == recentOutboxId));

            var audit = await db.AuditLogs.AsNoTracking()
                .Where(entry => entry.Action == "retention.purged")
                .OrderByDescending(entry => entry.OccurredAtUtc)
                .FirstAsync();
            Assert.Equal("system", audit.ActorRole);
            Assert.Equal("Retention", audit.ResourceType);
            Assert.Null(audit.PatientId);
            Assert.Null(audit.ActorId);
            var details = JsonDocument.Parse(audit.Details!).RootElement;
            Assert.Equal(1, details.GetProperty("waitlistEntries").GetInt32());
            Assert.Equal(1, details.GetProperty("bookingArchiveJobs").GetInt32());
            Assert.Equal(1, details.GetProperty("bookingArchiveJobIds").GetArrayLength());
            Assert.Equal(1, details.GetProperty("processedOutboxMessages").GetInt32());
            Assert.True(details.TryGetProperty("waitlistCutoff", out _));
            Assert.True(details.TryGetProperty("bookingCutoff", out _));
            Assert.True(details.TryGetProperty("outboxCutoff", out _));
        }
    }

    private async Task<Seeded> SeedBookingAsync()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var doctorId = ClinicId.New();
        var patientId = ClinicId.New();
        var slotId = ClinicId.New();
        db.Doctors.Add(new Doctor(doctorId, "Dr Audit"));
        db.Patients.Add(new Patient(patientId, "Audit Patient", $"{patientId:N}@example.test"));
        db.Slots.Add(new Slot(slotId, doctorId, DateTime.UtcNow.AddDays(30), false));
        await db.SaveChangesAsync();
        return new Seeded(doctorId, patientId, slotId);
    }

    private sealed record Seeded(Guid DoctorId, Guid PatientId, Guid SlotId);
}
