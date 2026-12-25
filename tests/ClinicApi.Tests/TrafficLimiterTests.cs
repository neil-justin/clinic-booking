using ClinicApi.Platform;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClinicApi.Tests;

public class TrafficLimiterTests
{
    [Fact]
    public async Task RequestRateLimiter_PermitsUntilLimitThenResetsAfterWindow()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero));
        var limiter = new RequestRateLimiter(null, clock, NullLogger<RequestRateLimiter>.Instance);

        var first = await limiter.AcquireAsync("api", "caller-1", 2, TimeSpan.FromSeconds(60));
        var second = await limiter.AcquireAsync("api", "caller-1", 2, TimeSpan.FromSeconds(60));
        var denied = await limiter.AcquireAsync("api", "caller-1", 2, TimeSpan.FromSeconds(60));
        clock.Advance(TimeSpan.FromSeconds(61));
        var afterWindow = await limiter.AcquireAsync("api", "caller-1", 2, TimeSpan.FromSeconds(60));

        Assert.True(first.Allowed);
        Assert.True(second.Allowed);
        Assert.False(denied.Allowed);
        Assert.Equal(60, denied.RetryAfterSeconds);
        Assert.True(afterWindow.Allowed);
    }

    [Fact]
    public async Task RequestRateLimiter_CountsEachCallerSeparately()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero));
        var limiter = new RequestRateLimiter(null, clock, NullLogger<RequestRateLimiter>.Instance);

        await limiter.AcquireAsync("api", "caller-1", 1, TimeSpan.FromSeconds(60));
        var other = await limiter.AcquireAsync("api", "caller-2", 1, TimeSpan.FromSeconds(60));
        var same = await limiter.AcquireAsync("api", "caller-1", 1, TimeSpan.FromSeconds(60));

        Assert.True(other.Allowed);
        Assert.False(same.Allowed);
    }

    [Fact]
    public async Task RequestRateLimiter_NonPositiveLimitAllowsAll()
    {
        var limiter = new RequestRateLimiter(
            null,
            new ManualClock(DateTimeOffset.UtcNow),
            NullLogger<RequestRateLimiter>.Instance);

        var decided = await limiter.AcquireAsync("api", "caller-1", 0, TimeSpan.FromSeconds(60));

        Assert.True(decided.Allowed);
    }

    [Fact]
    public async Task ConcurrencyLimiter_QueueFullRejectsAndReleaseAdmitsWaiter()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var limiter = new ConcurrencyLimiter(
            null,
            clock,
            Config(new Dictionary<string, string?>
            {
                ["Traffic:Concurrency:PermitLimit"] = "1",
                ["Traffic:Concurrency:QueueLimit"] = "1",
                ["Traffic:Concurrency:QueueTimeoutMs"] = "1000",
            }),
            NullLogger<ConcurrencyLimiter>.Instance);

        var first = await limiter.AcquireAsync();
        var queued = limiter.AcquireAsync();
        var rejected = await limiter.AcquireAsync();
        await first.Lease!.DisposeAsync();
        var admitted = await queued.WaitAsync(TimeSpan.FromSeconds(5));
        await admitted.Lease!.DisposeAsync();

        Assert.True(first.Admitted);
        Assert.False(rejected.Admitted);
        Assert.Equal(1, rejected.RetryAfterSeconds);
        Assert.True(admitted.Admitted);
    }

    [Fact]
    public async Task ConcurrencyLimiter_QueueTimeoutRejects()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var limiter = new ConcurrencyLimiter(
            null,
            clock,
            Config(new Dictionary<string, string?>
            {
                ["Traffic:Concurrency:PermitLimit"] = "1",
                ["Traffic:Concurrency:QueueLimit"] = "1",
                ["Traffic:Concurrency:QueueTimeoutMs"] = "50",
            }),
            NullLogger<ConcurrencyLimiter>.Instance);

        var first = await limiter.AcquireAsync();
        var timedOut = await limiter.AcquireAsync();
        await first.Lease!.DisposeAsync();
        var afterRelease = await limiter.AcquireAsync();
        await afterRelease.Lease!.DisposeAsync();

        Assert.False(timedOut.Admitted);
        Assert.True(afterRelease.Admitted);
    }

    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
