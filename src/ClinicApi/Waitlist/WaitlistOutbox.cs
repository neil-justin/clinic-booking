using System.Text.Json;
using ClinicApi.Data;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Waitlist;

/// <summary>Claims pending outbox rows with FOR UPDATE SKIP LOCKED and sends each exactly within the lock.</summary>
public sealed class WaitlistOutbox(
    ClinicDbContext db,
    INotificationSender sender,
    IConfiguration configuration)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly int _batchSize = configuration.GetValue("Outbox:BatchSize", 10);

    public async Task<int> DispatchOnceAsync(CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var messages = await db.OutboxMessages
            .FromSqlRaw(
                """
                SELECT * FROM "OutboxMessages"
                WHERE "ProcessedAtUtc" IS NULL
                ORDER BY "CreatedAtUtc"
                LIMIT {0}
                FOR UPDATE SKIP LOCKED
                """,
                _batchSize)
            .ToListAsync(ct);

        foreach (var message in messages)
        {
            var notification = JsonSerializer.Deserialize<WaitlistNotification>(message.Payload, JsonOptions)
                ?? throw new InvalidOperationException("Outbox payload is empty.");
            await sender.SendAsync(notification, ct);
            message.ProcessedAtUtc = DateTime.UtcNow;
            message.Attempts += 1;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return messages.Count;
    }
}
