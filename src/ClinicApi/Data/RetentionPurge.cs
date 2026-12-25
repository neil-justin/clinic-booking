using System.Text.Json;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Data;

public sealed record RetentionPurgeResult(
    int WaitlistEntries,
    int BookingArchiveJobs,
    int ProcessedOutboxMessages,
    int BookingEvents,
    DateTime PurgedAtUtc);

/// <summary>
/// Deletes data past its retention window, enqueues closed booking partitions for archive,
/// and records the run in the append-only audit log in the same transaction.
/// </summary>
public sealed class RetentionPurge(
    ClinicDbContext db,
    BookingArchive archive,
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
        var bookingEventCutoff = now.AddDays(-configuration.GetValue("Retention:BookingEventDays", 7));

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtext('clinic_retention'))", ct);

        var waitlistEntries = await db.Waitlist
            .Where(entry => entry.CreatedAtUtc < waitlistCutoff)
            .ExecuteDeleteAsync(ct);
        var bookingArchiveJobs = await archive.EnqueueDueAsync(now, ct);
        var processedOutboxMessages = await db.OutboxMessages
            .Where(message => message.ProcessedAtUtc != null && message.ProcessedAtUtc < outboxCutoff)
            .ExecuteDeleteAsync(ct);
        var bookingEvents = await db.BookingEvents
            .Where(entry => entry.OccurredAtUtc < bookingEventCutoff)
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
                bookingArchiveJobs = bookingArchiveJobs.Count,
                bookingArchiveJobIds = bookingArchiveJobs.Select(job => job.Id),
                processedOutboxMessages,
                bookingEvents,
                waitlistCutoff,
                bookingCutoff,
                outboxCutoff,
                bookingEventCutoff,
            }, JsonOptions)));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return new RetentionPurgeResult(
            waitlistEntries, bookingArchiveJobs.Count, processedOutboxMessages, bookingEvents, now);
    }
}
