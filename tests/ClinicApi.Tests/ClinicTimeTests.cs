using ClinicApi.Domain;
using Microsoft.Extensions.Configuration;

namespace ClinicApi.Tests;

public class ClinicTimeTests
{
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    private static readonly Guid DoctorId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    [Fact]
    public void DayRangeUtc_SpringForwardDayIs23Hours()
    {
        var time = new ClinicTime(TimeProvider.System, NewYork);

        var (start, end) = time.DayRangeUtc(new DateOnly(2027, 3, 14));

        Assert.Equal(Utc(2027, 3, 14, 5), start);
        Assert.Equal(Utc(2027, 3, 15, 4), end);
        Assert.Equal(TimeSpan.FromHours(23), end - start);
        Assert.Equal(DateTimeKind.Utc, start.Kind);
    }

    [Fact]
    public void DayRangeUtc_FallBackDayIs25Hours()
    {
        var time = new ClinicTime(TimeProvider.System, NewYork);

        var (start, end) = time.DayRangeUtc(new DateOnly(2027, 11, 7));

        Assert.Equal(Utc(2027, 11, 7, 4), start);
        Assert.Equal(Utc(2027, 11, 8, 5), end);
        Assert.Equal(TimeSpan.FromHours(25), end - start);
    }

    [Fact]
    public void LocalDate_UsesClinicTimeZone()
    {
        var time = new ClinicTime(TimeProvider.System, NewYork);

        Assert.Equal(new DateOnly(2027, 3, 13), time.LocalDate(Utc(2027, 3, 14, 4, 59)));
        Assert.Equal(new DateOnly(2027, 3, 14), time.LocalDate(Utc(2027, 3, 14, 5, 0)));
    }

    [Fact]
    public void UtcNow_UsesInjectedClock()
    {
        var now = new DateTimeOffset(2027, 3, 14, 6, 30, 0, TimeSpan.Zero);
        var time = new ClinicTime(new FixedTime(now), NewYork);

        Assert.Equal(now.UtcDateTime, time.UtcNow);
    }

    [Fact]
    public void ForDate_IncludesSlotsInsideClinicLocalDayAcrossSpringForward()
    {
        var before = Slot(Utc(2027, 3, 14, 4, 59));
        var start = Slot(Utc(2027, 3, 14, 5, 0));
        var late = Slot(Utc(2027, 3, 15, 3, 30));
        var after = Slot(Utc(2027, 3, 15, 4, 0));
        var time = new ClinicTime(TimeProvider.System, NewYork);

        var result = SlotSearch.ForDate([before, start, late, after], new DateOnly(2027, 3, 14), null, time);

        Assert.Equal([start.Id, late.Id], result.Select(slot => slot.Id));
    }

    [Fact]
    public void DayRangeUtc_ManilaDayIs24Hours()
    {
        var manila = TimeZoneInfo.FindSystemTimeZoneById("Asia/Manila");
        var time = new ClinicTime(TimeProvider.System, manila);

        var (start, end) = time.DayRangeUtc(new DateOnly(2027, 3, 14));

        Assert.Equal(Utc(2027, 3, 13, 16), start);
        Assert.Equal(Utc(2027, 3, 14, 16), end);
        Assert.Equal(TimeSpan.FromHours(24), end - start);
    }

    [Fact]
    public void FromConfiguration_DefaultsToManilaAndRejectsUnknownZone()
    {
        var defaults = new ConfigurationBuilder().Build();
        var configured = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Clinic:TimeZone"] = "America/New_York" })
            .Build();
        var invalid = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Clinic:TimeZone"] = "Not/AZone" })
            .Build();

        Assert.Equal("Asia/Manila", ClinicTime.FromConfiguration(TimeProvider.System, defaults).TimeZone.Id);
        Assert.Equal("America/New_York", ClinicTime.FromConfiguration(TimeProvider.System, configured).TimeZone.Id);
        var exception = Assert.Throws<InvalidOperationException>(() => ClinicTime.FromConfiguration(TimeProvider.System, invalid));
        Assert.Contains("Not/AZone", exception.Message);
    }

    [Fact]
    public void DayRangeUtc_FallBackAtMidnightStartsAtEarlierInstant()
    {
        var havana = TimeZoneInfo.FindSystemTimeZoneById("America/Havana");
        var time = new ClinicTime(TimeProvider.System, havana);

        var (start, end) = time.DayRangeUtc(new DateOnly(2027, 11, 7));

        Assert.Equal(Utc(2027, 11, 7, 4), start);
        Assert.Equal(Utc(2027, 11, 8, 5), end);
        Assert.Equal(TimeSpan.FromHours(25), end - start);
    }

    [Fact]
    public void DayRangeUtc_SpringForwardAtMidnightStartsAtFirstValidTime()
    {
        var santiago = TimeZoneInfo.FindSystemTimeZoneById("America/Santiago");
        var time = new ClinicTime(TimeProvider.System, santiago);

        var (start, end) = time.DayRangeUtc(new DateOnly(2027, 9, 5));

        Assert.Equal(Utc(2027, 9, 5, 4), start);
        Assert.Equal(Utc(2027, 9, 6, 3), end);
        Assert.Equal(TimeSpan.FromHours(23), end - start);
    }

    private static Slot Slot(DateTime startsAtUtc) => new(Guid.NewGuid(), DoctorId, startsAtUtc, false);

    private static DateTime Utc(int year, int month, int day, int hour, int minute = 0) =>
        new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
