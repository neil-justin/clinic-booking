using ClinicApi.Platform;

using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace ClinicApi.Tests;

public class FeatureFlagsTests
{
    private static FeatureFlags Flags(
        bool enabled,
        int percentage,
        int hours = 2,
        string? expiresOn = null,
        DateTimeOffset? now = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Features:SameDayCutoff:Enabled"] = enabled.ToString(),
            ["Features:SameDayCutoff:Percentage"] = percentage.ToString(CultureInfo.InvariantCulture),
            ["Features:SameDayCutoff:Hours"] = hours.ToString(CultureInfo.InvariantCulture),
        };
        if (expiresOn is not null)
            settings["Features:SameDayCutoff:ExpiresOn"] = expiresOn;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return now is null ? new FeatureFlags(configuration) : new FeatureFlags(configuration, new FixedTime(now.Value));
    }

    [Fact]
    public void KillSwitch_OffAtFullPercentage_ReturnsFalse()
    {
        var flags = Flags(enabled: false, percentage: 100);

        Assert.False(flags.IsOn("SameDayCutoff", "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"));
    }

    [Fact]
    public void FullPercentage_ReturnsTrueForEveryCohort()
    {
        var flags = Flags(enabled: true, percentage: 100);

        Assert.All(Enumerable.Range(0, 50), i => Assert.True(flags.IsOn("SameDayCutoff", $"cohort-{i}")));
    }

    [Fact]
    public void ZeroPercentage_ReturnsFalseForEveryCohort()
    {
        var flags = Flags(enabled: true, percentage: 0);

        Assert.All(Enumerable.Range(0, 50), i => Assert.False(flags.IsOn("SameDayCutoff", $"cohort-{i}")));
    }

    [Fact]
    public void Bucket_IsStableForTheSameCohort()
    {
        var first = FeatureFlags.Bucket("SameDayCutoff", "doctor-7");

        Assert.Equal(first, FeatureFlags.Bucket("SameDayCutoff", "doctor-7"));
    }

    [Fact]
    public void Bucket_DiffersBetweenFlagNames()
    {
        Assert.NotEqual(
            FeatureFlags.Bucket("SameDayCutoff", "doctor-7"),
            FeatureFlags.Bucket("OtherFeature", "doctor-7"));
    }

    [Fact]
    public void HalfPercentage_TurnsOnRoughlyHalfTheCohorts()
    {
        var flags = Flags(enabled: true, percentage: 50);

        var on = Enumerable.Range(0, 1000).Count(i => flags.IsOn("SameDayCutoff", $"patient-{i}"));

        Assert.InRange(on, 400, 600);
    }

    [Fact]
    public void GetInt_ReturnsConfiguredValue()
    {
        Assert.Equal(5, Flags(enabled: true, percentage: 100, hours: 5).GetInt("SameDayCutoff", "Hours", 2));
    }

    [Fact]
    public void GetInt_FallsBackWhenUnset()
    {
        var flags = Flags(enabled: true, percentage: 100);

        Assert.Equal(2, flags.GetInt("OtherFeature", "Hours", 2));
    }

    [Fact]
    public void ExpiredFlag_ReturnsFalseAtFullPercentage()
    {
        var flags = Flags(
            enabled: true,
            percentage: 100,
            expiresOn: "2027-03-31",
            now: new DateTimeOffset(2027, 4, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.False(flags.IsOn("SameDayCutoff", "doctor-7"));
    }

    [Fact]
    public void FlagExpiresOnItsExpiryDate_IsStillOn()
    {
        var flags = Flags(
            enabled: true,
            percentage: 100,
            expiresOn: "2027-03-31",
            now: new DateTimeOffset(2027, 3, 31, 12, 0, 0, TimeSpan.Zero));

        Assert.True(flags.IsOn("SameDayCutoff", "doctor-7"));
    }

    [Fact]
    public void FlagWithMalformedExpiry_IsOff()
    {
        var flags = Flags(enabled: true, percentage: 100, expiresOn: "not-a-date");

        Assert.False(flags.IsOn("SameDayCutoff", "doctor-7"));
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
