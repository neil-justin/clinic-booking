using ClinicApi.Platform;
using Microsoft.Extensions.Configuration;

namespace ClinicApi.Tests;

public class DatabasePoolMonitorTests
{
    [Fact]
    public void Snapshot_MarksPoolSaturatedAtConfiguredRatio()
    {
        var monitor = new DatabasePoolMonitor(Config(max: 4, ratio: 0.75));

        for (var i = 0; i < 3; i++)
            monitor.Opened(DatabasePoolMonitor.Writer);

        var snapshot = monitor.Snapshot();
        var writer = snapshot[DatabasePoolMonitor.Writer];

        Assert.Equal(3, writer.Busy);
        Assert.Equal(4, writer.Max);
        Assert.Equal(0.75, writer.Saturation);
        Assert.True(writer.Saturated);
        Assert.False(snapshot[DatabasePoolMonitor.Reader].Saturated);
    }

    [Fact]
    public void Closed_ClearsSaturationWithoutGoingNegative()
    {
        var monitor = new DatabasePoolMonitor(Config(max: 4, ratio: 0.75));
        for (var i = 0; i < 3; i++)
            monitor.Opened(DatabasePoolMonitor.Writer);

        monitor.Closed(DatabasePoolMonitor.Writer);
        monitor.Closed(DatabasePoolMonitor.Writer);
        monitor.Closed(DatabasePoolMonitor.Writer);
        monitor.Closed(DatabasePoolMonitor.Writer);

        var writer = monitor.Snapshot()[DatabasePoolMonitor.Writer];
        Assert.Equal(0, writer.Busy);
        Assert.Equal(0, writer.Saturation);
        Assert.False(writer.Saturated);
    }

    private static IConfiguration Config(int max, double ratio) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Resilience:DatabasePoolMaxSize"] = max.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Resilience:DatabasePoolSaturationRatio"] = ratio.ToString(System.Globalization.CultureInfo.InvariantCulture),
            })
            .Build();
}
