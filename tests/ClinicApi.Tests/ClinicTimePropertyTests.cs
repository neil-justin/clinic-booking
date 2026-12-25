using ClinicApi.Domain;
using FsCheck;
using FsCheck.Xunit;

namespace ClinicApi.Tests;

public class ClinicTimePropertyTests
{
    private static readonly TimeZoneInfo[] Zones =
    [
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Manila"),
        TimeZoneInfo.FindSystemTimeZoneById("America/New_York"),
        TimeZoneInfo.FindSystemTimeZoneById("Europe/London"),
        TimeZoneInfo.FindSystemTimeZoneById("Australia/Lord_Howe"),
        TimeZoneInfo.FindSystemTimeZoneById("America/Santiago"),
        TimeZoneInfo.FindSystemTimeZoneById("America/Havana"),
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Beirut"),
    ];

    [Property(MaxTest = 300)]
    public void DayRangeUtc_ConsecutiveDaysPartitionTheCalendar(int dayOffset, int zoneIndex)
    {
        var date = Date(dayOffset);
        var time = Time(zoneIndex);
        var (start, end) = time.DayRangeUtc(date);
        var (_, previousEnd) = time.DayRangeUtc(date.AddDays(-1));
        var (nextStart, _) = time.DayRangeUtc(date.AddDays(1));

        Assert.Equal(start, previousEnd);
        Assert.Equal(end, nextStart);
        Assert.True(start < end);
        Assert.InRange(end - start, TimeSpan.FromHours(23), TimeSpan.FromHours(25));
    }

    [Property(MaxTest = 300)]
    public void LocalDate_MapsEveryInstantToExactlyOneClinicDay(int dayOffset, int secondOffset, int zoneIndex)
    {
        var time = Time(zoneIndex);
        var utcDate = Date(dayOffset);
        var instant = utcDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)
            .AddSeconds((secondOffset & 0x7fffffff) % 86400);

        var localDate = time.LocalDate(instant);
        var (start, end) = time.DayRangeUtc(localDate);
        var (previousStart, previousEnd) = time.DayRangeUtc(localDate.AddDays(-1));
        var (nextStart, nextEnd) = time.DayRangeUtc(localDate.AddDays(1));

        Assert.True(start <= instant && instant < end);
        Assert.False(instant >= previousStart && instant < previousEnd);
        Assert.False(instant >= nextStart && instant < nextEnd);
        Assert.Equal(localDate, time.LocalDate(start));
        Assert.Equal(localDate, time.LocalDate(end.AddTicks(-1)));
        Assert.Equal(localDate.AddDays(-1), time.LocalDate(start.AddTicks(-1)));
        Assert.Equal(localDate.AddDays(1), time.LocalDate(end));
        Assert.Equal(end, nextStart);
        Assert.Equal(start, previousEnd);
    }

    private static DateOnly Date(int offset) =>
        new DateOnly(2027, 1, 1).AddDays((offset & 0x7fffffff) % 3650);

    private static ClinicTime Time(int zoneIndex) =>
        new(TimeProvider.System, Zones[(zoneIndex & 0x7fffffff) % Zones.Length]);
}
