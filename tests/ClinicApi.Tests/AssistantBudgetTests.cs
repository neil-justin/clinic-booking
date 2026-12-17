using ClinicApi.Assistant;
using Microsoft.Extensions.Configuration;

namespace ClinicApi.Tests;

public class AssistantBudgetTests
{
    [Fact]
    public void Record_ConsumesBudgetPerCaller()
    {
        var time = new FixedTime(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        var budget = Budget(time, 100);

        budget.Record("caller-a", 60);

        Assert.Equal(40, budget.Remaining("caller-a"));
        Assert.Equal(100, budget.Remaining("caller-b"));
        Assert.False(budget.IsExhausted("caller-a"));
    }

    [Fact]
    public void IsExhausted_AtLimit()
    {
        var time = new FixedTime(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        var budget = Budget(time, 100);

        budget.Record("caller-a", 60);
        budget.Record("caller-a", 50);

        Assert.True(budget.IsExhausted("caller-a"));
        Assert.Equal(0, budget.Remaining("caller-a"));
    }

    [Fact]
    public void NextDay_ResetsBudget()
    {
        var time = new FixedTime(new DateTimeOffset(2026, 12, 17, 23, 59, 0, TimeSpan.Zero));
        var budget = Budget(time, 100);
        budget.Record("caller-a", 100);
        Assert.True(budget.IsExhausted("caller-a"));

        time.Now = time.Now.AddMinutes(2);

        Assert.False(budget.IsExhausted("caller-a"));
        Assert.Equal(100, budget.Remaining("caller-a"));
    }

    [Fact]
    public void TimeUntilReset_ReturnsNextUtcMidnight()
    {
        var time = new FixedTime(new DateTimeOffset(2026, 12, 17, 23, 30, 0, TimeSpan.Zero));
        var budget = Budget(time, 100);

        Assert.Equal(TimeSpan.FromMinutes(30), budget.TimeUntilReset());
    }

    private static AssistantBudget Budget(FixedTime time, int limit) =>
        new(
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Assistant:DailyTokenLimit"] = limit.ToString(System.Globalization.CultureInfo.InvariantCulture),
                })
                .Build(),
            time);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
