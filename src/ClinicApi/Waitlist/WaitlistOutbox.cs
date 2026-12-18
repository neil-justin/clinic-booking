using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Waitlist;

/// <summary>
/// Claims pending outbox rows with FOR UPDATE SKIP LOCKED, gives each a short lease and a
/// monotonic fencing token, and rejects a stale dispatcher's write after its lease expires.
/// </summary>
public sealed class WaitlistOutbox(
    ClinicDbContext db,
    INotificationSender sender,
    IConfiguration configuration)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly int _batchSize = configuration.GetValue("Outbox:BatchSize", 10);
    private readonly int _leaseSeconds = configuration.GetValue("Outbox:LeaseSeconds", 30);

    public async Task<int> DispatchOnceAsync(CancellationToken ct)
    {
        var claimed = await ClaimAsync(Guid.NewGuid(), ct);
        var processed = 0;
        foreach (var message in claimed)
        {
            var notification = JsonSerializer.Deserialize<WaitlistNotification>(message.Payload, JsonOptions)
                ?? throw new InvalidOperationException("Outbox payload is empty.");
            await sender.SendAsync(notification, ct);
            if (await TryMarkProcessedAsync(message.Id, message.LeaseToken!.Value, ct))
                processed += 1;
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
}
