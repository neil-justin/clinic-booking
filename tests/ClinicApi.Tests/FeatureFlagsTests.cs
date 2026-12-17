using ClinicApi.Platform;

using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace ClinicApi.Tests;

public class FeatureFlagsTests
{
    private static FeatureFlags Flags(bool enabled, int percentage, int hours = 2) =>
        new(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Features:SameDayCutoff:Enabled"] = enabled.ToString(),
                ["Features:SameDayCutoff:Percentage"] = percentage.ToString(CultureInfo.InvariantCulture),
                ["Features:SameDayCutoff:Hours"] = hours.ToString(CultureInfo.InvariantCulture),
            })
            .Build());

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
}
