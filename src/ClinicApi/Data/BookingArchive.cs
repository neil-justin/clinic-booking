using System.Text.RegularExpressions;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Data;

/// <summary>
/// Detaches closed monthly Bookings partitions and moves their rows into BookingsArchive
/// in small batches, recording progress in BookingArchiveJobs.
/// </summary>
public sealed class BookingArchive(
    ClinicDbContext db,
    IConfiguration configuration,
    TimeProvider timeProvider)
{
    private static readonly Regex PartitionName = new(
        @"^Bookings_(\d{4})_(\d{2})$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<IReadOnlyList<BookingArchiveJob>> EnqueueDueAsync(
        DateTime utcNow, CancellationToken ct)
    {
        var retentionDays = configuration.GetValue("Retention:BookingDays", 365);
        var cutoff = utcNow.AddDays(-retentionDays);
        var months = await ListPartitionMonthsAsync(ct);
        var jobs = new List<BookingArchiveJob>();

        foreach (var month in months.Where(month => month.AddMonths(1) <= cutoff))
        {
            if (await db.BookingArchiveJobs.AnyAsync(job => job.MonthStartUtc == month, ct))
                continue;

            var total = await CountPartitionAsync(BookingPartitions.Name(month), ct);
            var job = new BookingArchiveJob
            {
                Id = ClinicId.New(),
                MonthStartUtc = month,
                Status = BookingArchiveStatus.Pending,
                TotalRows = total,
                MovedRows = 0,
                RequestedAtUtc = utcNow,
            };
            db.BookingArchiveJobs.Add(job);
            jobs.Add(job);
        }

        if (jobs.Count > 0)
            await db.SaveChangesAsync(ct).WaitAsync(ct);
        return jobs;
    }

    public async Task<BookingArchiveJob?> ProcessNextBatchAsync(
        CancellationToken ct, int? batchSize = null)
    {
        var size = Math.Max(1, batchSize ?? configuration.GetValue("Archive:BatchSize", 500));
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
        await db.Database
            .ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('clinic_booking_archive'))", ct)
            .WaitAsync(ct);

        var job = await db.BookingArchiveJobs
            .Where(job => job.Status == BookingArchiveStatus.Pending || job.Status == BookingArchiveStatus.Running)
            .OrderBy(job => job.MonthStartUtc)
            .FirstOrDefaultAsync(ct)
            .WaitAsync(ct);
        if (job is null)
        {
            await transaction.CommitAsync(ct).WaitAsync(ct);
            return null;
        }

        var partition = BookingPartitions.Name(job.MonthStartUtc);
        try
        {
            if (job.Status == BookingArchiveStatus.Pending)
            {
                var attached = await db.Database.SqlQueryRaw<long>(
                    """
                    SELECT count(*)::bigint AS "Value"
                    FROM pg_inherits i
                    JOIN pg_class c ON c.oid = i.inhrelid
                    JOIN pg_class p ON p.oid = i.inhparent
                    WHERE p.relname = 'Bookings' AND c.relname = {0}
                    """, partition).SingleAsync(ct).WaitAsync(ct);
                if (attached == 0)
                    throw new InvalidOperationException($"Partition {partition} is not attached.");

                var detachSql = $"ALTER TABLE \"Bookings\" DETACH PARTITION \"{partition}\"";
                await db.Database.ExecuteSqlRawAsync(detachSql, ct).WaitAsync(ct);
                job.TotalRows = await CountPartitionAsync(partition, ct);
                job.MovedRows = 0;
                job.Status = BookingArchiveStatus.Running;
                job.StartedAtUtc = now;
                await db.SaveChangesAsync(ct).WaitAsync(ct);
            }

            job.MovedRows += await MoveBatchAsync(partition, size, now, ct);
            var remaining = await CountPartitionAsync(partition, ct);
            if (remaining == 0)
            {
                var dropSql = $"DROP TABLE \"{partition}\"";
                await db.Database.ExecuteSqlRawAsync(dropSql, ct).WaitAsync(ct);
                job.TotalRows = job.MovedRows;
                job.Status = BookingArchiveStatus.Completed;
                job.CompletedAtUtc = now;
            }

            await db.SaveChangesAsync(ct).WaitAsync(ct);
            await transaction.CommitAsync(ct).WaitAsync(ct);
            return job;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await transaction.RollbackAsync(CancellationToken.None).WaitAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            await using var failure = await db.Database.BeginTransactionAsync(CancellationToken.None);
            var failed = await db.BookingArchiveJobs
                .SingleAsync(item => item.Id == job.Id, CancellationToken.None);
            failed.Status = BookingArchiveStatus.Failed;
            failed.Error = ex.Message;
            failed.CompletedAtUtc = now;
            await db.SaveChangesAsync(CancellationToken.None);
            await failure.CommitAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task<long> MoveBatchAsync(
        string partition, int batchSize, DateTime archivedAtUtc, CancellationToken ct)
    {
        var sql =
            $$"""
            WITH moved AS (
                DELETE FROM "{{partition}}"
                WHERE "Id" IN (
                    SELECT "Id" FROM "{{partition}}"
                    ORDER BY "Id"
                    LIMIT {0}
                    FOR UPDATE SKIP LOCKED
                )
                RETURNING "Id", "SlotId", "PatientId", "CreatedAtUtc", "SlotStartsAtUtc", "Version"
            )
            INSERT INTO "BookingsArchive"
                ("Id", "SlotId", "PatientId", "CreatedAtUtc", "SlotStartsAtUtc", "Version", "ArchivedAtUtc")
            SELECT "Id", "SlotId", "PatientId", "CreatedAtUtc", "SlotStartsAtUtc", "Version", {1} FROM moved
            ON CONFLICT ("Id") DO NOTHING
            """;
        return await db.Database
            .ExecuteSqlRawAsync(sql, [batchSize, archivedAtUtc], ct)
            .WaitAsync(ct);
    }

    private async Task<long> CountPartitionAsync(string partition, CancellationToken ct)
    {
        var sql = $"SELECT count(*)::bigint AS \"Value\" FROM \"{partition}\"";
        return await db.Database
            .SqlQueryRaw<long>(sql)
            .SingleAsync(ct)
            .WaitAsync(ct);
    }

    private async Task<List<DateTime>> ListPartitionMonthsAsync(CancellationToken ct)
    {
        var names = await db.Database.SqlQueryRaw<string>(
                """
                SELECT c.relname AS "Value"
                FROM pg_inherits i
                JOIN pg_class c ON c.oid = i.inhrelid
                JOIN pg_class p ON p.oid = i.inhparent
                WHERE p.relname = 'Bookings'
                """)
            .ToListAsync(ct)
            .WaitAsync(ct);

        var months = new List<DateTime>();
        foreach (var name in names)
        {
            var match = PartitionName.Match(name);
            if (!match.Success)
                continue;
            var year = int.Parse(match.Groups[1].Value);
            var month = int.Parse(match.Groups[2].Value);
            months.Add(new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc));
        }
        return months.OrderBy(month => month).ToList();
    }
}
