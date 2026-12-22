using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Data;

/// <summary>Creates monthly Bookings partitions ahead of writes.</summary>
public static class BookingPartitions
{
    public const int DefaultMonthsAhead = 12;

    public static DateTime MonthStart(DateTime value) =>
        new(value.Year, value.Month, 1, 0, 0, 0, DateTimeKind.Utc);

    public static string Name(DateTime monthStartUtc) =>
        $"Bookings_{monthStartUtc.ToString("yyyy_MM", CultureInfo.InvariantCulture)}";

    public static async Task EnsureMonthAsync(
        ClinicDbContext db, DateTime valueUtc, CancellationToken ct = default)
    {
        var start = MonthStart(valueUtc.ToUniversalTime());
        var end = start.AddMonths(1);
        var name = Name(start);
        var from = start.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var to = end.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var sql = $"""
            CREATE TABLE IF NOT EXISTS "{name}" PARTITION OF "Bookings"
            FOR VALUES FROM ('{from}') TO ('{to}')
            """;
        await db.Database.ExecuteSqlRawAsync(sql, ct).WaitAsync(ct);
    }

    public static async Task EnsureRangeAsync(
        ClinicDbContext db, DateTime valueUtc, int monthsAhead, CancellationToken ct = default)
    {
        var start = MonthStart(valueUtc.ToUniversalTime());
        for (var i = 0; i <= monthsAhead; i++)
            await EnsureMonthAsync(db, start.AddMonths(i), ct);
    }
}
