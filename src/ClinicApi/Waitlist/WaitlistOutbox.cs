using System.Diagnostics;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Waitlist;

/// <summary>
/// Claims outbox rows with a lease and fencing token, parks poison messages in a dead-letter
/// table, replays them on demand, and keeps the original traceparent on every attempt.
/// </summary>
public sealed class WaitlistOutbox(
    ClinicDbContext db,
    INotificationSender sender,
    IConfiguration configuration)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly int _batchSize = configuration.GetValue("Outbox:BatchSize", 10);
    private readonly int _leaseSeconds = configuration.GetValue("Outbox:LeaseSeconds", 30);
    private readonly int _maxAttempts = configuration.GetValue("Outbox:MaxAttempts", 5);

    public async Task<int> DispatchOnceAsync(CancellationToken ct)
    {
        var claimed = await ClaimAsync(Guid.NewGuid(), ct);
        var processed = 0;
        foreach (var message in claimed)
        {
            try
            {
                var notification = JsonSerializer.Deserialize<WaitlistNotification>(message.Payload, JsonOptions)
                    ?? throw new InvalidOperationException("Outbox payload is empty.");
                await SendWithTraceAsync(message, notification, ct);
                if (await TryMarkProcessedAsync(message.Id, message.LeaseToken!.Value, ct))
                    processed += 1;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                await RecordFailureAsync(message, ex, ct);
            }
        }
        return processed;
    }

    public async Task<IReadOnlyList<OutboxMessage>> ClaimAsync(Guid owner, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var claimed = await db.OutboxMessages
            .FromSqlRaw(
                """
                WITH claimed AS (
                    SELECT "Id" FROM "OutboxMessages"
                    WHERE "ProcessedAtUtc" IS NULL
                      AND ("LockedUntilUtc" IS NULL OR "LockedUntilUtc" <= now())
                    ORDER BY "CreatedAtUtc"
                    LIMIT {0}
                    FOR UPDATE SKIP LOCKED
                )
                UPDATE "OutboxMessages" AS message
                SET "LeaseOwner" = {1},
                    "LeaseToken" = nextval('"OutboxFencingTokenSequence"'),
                    "LockedUntilUtc" = now() + make_interval(secs => {2})
                FROM claimed
                WHERE message."Id" = claimed."Id"
                RETURNING message.*
                """,
                _batchSize,
                owner,
                _leaseSeconds)
            .AsNoTracking()
            .ToListAsync(ct);
        await transaction.CommitAsync(ct);
        return claimed;
    }

    public async Task<bool> TryMarkProcessedAsync(Guid messageId, long fencingToken, CancellationToken ct)
    {
        var updated = await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE "OutboxMessages"
            SET "ProcessedAtUtc" = now(),
                "Attempts" = "Attempts" + 1,
                "LeaseOwner" = NULL,
                "LeaseToken" = NULL,
                "LockedUntilUtc" = NULL
            WHERE "Id" = {0}
              AND "LeaseToken" = {1}
              AND "ProcessedAtUtc" IS NULL
              AND "LockedUntilUtc" > now()
            """,
            messageId,
            fencingToken);
        return updated == 1;
    }

    public async Task<bool> ReplayAsync(Guid deadLetterId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var inserted = await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "OutboxMessages"
                ("Id", "Type", "Payload", "CreatedAtUtc", "ProcessedAtUtc", "Attempts",
                 "LeaseOwner", "LeaseToken", "LockedUntilUtc", "TraceParent")
            SELECT "Id", "Type", "Payload", now(), NULL, 0, NULL, NULL, NULL, "TraceParent"
            FROM "OutboxDeadLetters"
            WHERE "Id" = {0}
            ON CONFLICT ("Id") DO NOTHING
            """,
            deadLetterId);
        if (inserted == 0)
        {
            await transaction.RollbackAsync(ct);
            return false;
        }

        await db.Database.ExecuteSqlRawAsync(
            """DELETE FROM "OutboxDeadLetters" WHERE "Id" = {0}""",
            deadLetterId);
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task<double> GetLagSecondsAsync(CancellationToken ct) =>
        await db.Database.SqlQueryRaw<double>(
            """
            SELECT COALESCE(EXTRACT(EPOCH FROM (now() - MIN("CreatedAtUtc"))), 0) AS "Value"
            FROM "OutboxMessages"
            WHERE "ProcessedAtUtc" IS NULL
            """).SingleAsync(ct);

    private async Task SendWithTraceAsync(
        OutboxMessage message, WaitlistNotification notification, CancellationToken ct)
    {
        using var activity = new Activity("waitlist.notify");
        if (ActivityContext.TryParse(message.TraceParent, null, out _))
            activity.SetParentId(message.TraceParent!);
        activity.Start();
        await sender.SendAsync(notification, ct);
    }

    private async Task RecordFailureAsync(OutboxMessage message, Exception error, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var nextAttempts = message.Attempts + 1;
        var errorText = error.Message.Length > 500 ? error.Message[..500] : error.Message;
        var updated = await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE "OutboxMessages"
            SET "Attempts" = {2},
                "LeaseOwner" = NULL,
                "LeaseToken" = NULL,
                "LockedUntilUtc" = NULL
            WHERE "Id" = {0}
              AND "LeaseToken" = {1}
              AND "ProcessedAtUtc" IS NULL
              AND "LockedUntilUtc" > now()
            """,
            message.Id,
            message.LeaseToken!.Value,
            nextAttempts);
        if (updated == 1 && nextAttempts >= _maxAttempts)
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO "OutboxDeadLetters"
                    ("Id", "Type", "Payload", "Attempts", "FailedAtUtc", "LastError", "TraceParent")
                SELECT "Id", "Type", "Payload", "Attempts", now(), {1}, "TraceParent"
                FROM "OutboxMessages"
                WHERE "Id" = {0}
                """,
                message.Id,
                errorText);
            await db.Database.ExecuteSqlRawAsync(
                """DELETE FROM "OutboxMessages" WHERE "Id" = {0}""",
                message.Id);
        }
        await transaction.CommitAsync(ct);
    }
}
