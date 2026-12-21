using System.Text.Json;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Data;

public sealed record RetentionPurgeResult(
    int WaitlistEntries,
    int Bookings,
    int ProcessedOutboxMessages,
    DateTime PurgedAtUtc);

/// <summary>
/// Deletes data past its retention window and records the run in the append-only audit log in
/// the same transaction, so a purge cannot commit without its audit row.
/// </summary>
public sealed class RetentionPurge(
    ClinicDbContext db,
    IConfiguration configuration,
    TimeProvider timeProvider)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<RetentionPurgeResult> PurgeAsync(CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var waitlistCutoff = now.AddDays(-configuration.GetValue("Retention:WaitlistDays", 30));
        var bookingCutoff = now.AddDays(-configuration.GetValue("Retention:BookingDays", 365));
        var outboxCutoff = now.AddDays(-configuration.GetValue("Retention:OutboxDays", 7));

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtext('clinic_retention'))", ct);

        var waitlistEntries = await db.Waitlist
            .Where(entry => entry.CreatedAtUtc < waitlistCutoff)
            .ExecuteDeleteAsync(ct);
        var bookings = await db.Bookings
            .Where(booking => db.Slots.Any(
                slot => slot.Id == booking.SlotId && slot.StartsAtUtc < bookingCutoff))
            .ExecuteDeleteAsync(ct);
        var processedOutboxMessages = await db.OutboxMessages
            .Where(message => message.ProcessedAtUtc != null && message.ProcessedAtUtc < outboxCutoff)
            .ExecuteDeleteAsync(ct);

        db.AuditLogs.Add(new AuditLog(
            ClinicId.New(),
            now,
            null,
            "system",
            "retention.purged",
            "Retention",
            null,
            null,
            null,
            JsonSerializer.Serialize(new
            {
                waitlistEntries,
                bookings,
                processedOutboxMessages,
                waitlistCutoff,
                bookingCutoff,
                outboxCutoff,
            }, JsonOptions)));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return new RetentionPurgeResult(waitlistEntries, bookings, processedOutboxMessages, now);
    }
}
