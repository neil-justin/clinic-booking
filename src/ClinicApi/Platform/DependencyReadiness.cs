using System.Diagnostics;
using System.Text.Json.Serialization;
using ClinicApi.Data;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Platform;

public sealed record DatabasePoolReport(int Busy, int Max, double Saturation, bool Saturated);

public sealed record DependencyHealth(
    string Status,
    bool Required,
    string Breaker,
    double LatencyMs,
    string? Detail,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, DatabasePoolReport>? Pools = null);

public sealed record ReadinessReport(
    string Status,
    string Version,
    DateTime CheckedAtUtc,
    IReadOnlyDictionary<string, DependencyHealth> Dependencies);

/// <summary>Probes each runtime dependency, gates it by a small breaker, and reports readiness.</summary>
public sealed class DependencyReadiness(
    IServiceScopeFactory scopes,
    SlotSearchCache cache,
    DatabasePoolMonitor pool,
    IConfiguration configuration,
    TimeProvider timeProvider,
    ILogger<DependencyReadiness> logger)
{
    public const string Database = "database";
    public const string Redis = "redis";

    private readonly object _gate = new();
    private readonly Dictionary<string, Breaker> _breakers = new()
    {
        [Database] = new(),
        [Redis] = new(),
    };
    private readonly int _failureThreshold = Math.Max(1, configuration.GetValue("Health:BreakerFailureThreshold", 2));
    private readonly TimeSpan _breakDuration = TimeSpan.FromMilliseconds(
        Math.Max(1, configuration.GetValue("Health:BreakerBreakMs", 5000)));
    private readonly TimeSpan _probeTimeout = TimeSpan.FromMilliseconds(
        Math.Max(1, configuration.GetValue("Health:ProbeTimeoutMs", 2000)));

    public async Task<ReadinessReport> CheckAsync(string version, CancellationToken ct)
    {
        var checkedAtUtc = timeProvider.GetUtcNow().UtcDateTime;
        var databaseTask = CheckDependencyAsync(Database, required: true, ProbeDatabaseAsync, ct);
        var redisTask = CheckDependencyAsync(Redis, required: false, ProbeRedisAsync, ct);
        await Task.WhenAll(databaseTask, redisTask);

        var dependencies = new Dictionary<string, DependencyHealth>
        {
            [Database] = await databaseTask,
            [Redis] = await redisTask,
        };
        var ready = dependencies.Values.Where(dependency => dependency.Required)
            .All(dependency => dependency.Status == "healthy");
        return new ReadinessReport(ready ? "ready" : "not_ready", version, checkedAtUtc, dependencies);
    }

    private async Task<DependencyHealth> CheckDependencyAsync(
        string name,
        bool required,
        Func<CancellationToken, Task<ProbeOutcome>> probe,
        CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (!TryEnterProbe(name, now))
        {
            return new DependencyHealth(
                required ? "unhealthy" : "degraded", required, "open", 0, "probe skipped while breaker is open");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_probeTimeout);
        var started = Stopwatch.GetTimestamp();
        try
        {
            var outcome = await probe(timeout.Token).WaitAsync(timeout.Token);
            var latencyMs = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1);
            var breaker = outcome.CountsAsFailure
                ? RecordFailure(name, now)
                : outcome.Status == "degraded" ? CurrentBreaker(name) : RecordSuccess(name);
            return new DependencyHealth(
                outcome.Status, required, breaker, latencyMs, outcome.Detail, outcome.Pools);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var latencyMs = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1);
            return new DependencyHealth(
                required ? "unhealthy" : "degraded",
                required,
                RecordFailure(name, timeProvider.GetUtcNow().UtcDateTime),
                latencyMs,
                "probe timed out");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Readiness probe for {Dependency} failed.", name);
            var latencyMs = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1);
            return new DependencyHealth(
                required ? "unhealthy" : "degraded",
                required,
                RecordFailure(name, timeProvider.GetUtcNow().UtcDateTime),
                latencyMs,
                "probe failed");
        }
    }

    private async Task<ProbeOutcome> ProbeDatabaseAsync(CancellationToken ct)
    {
        var pools = PoolReport();
        if (pools.Values.Any(state => state.Saturated))
            return new ProbeOutcome("degraded", "connection pool saturated", Pools: pools);

        await using var scope = scopes.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var reader = scope.ServiceProvider.GetRequiredService<ClinicReadDbContext>();
        await Task.WhenAll(
            writer.Database.ExecuteSqlRawAsync("SELECT 1", ct),
            reader.Database.ExecuteSqlRawAsync("SELECT 1", ct));
        return new ProbeOutcome("healthy", null, Pools: PoolReport());
    }

    private async Task<ProbeOutcome> ProbeRedisAsync(CancellationToken ct)
    {
        var ping = await cache.PingAsync(ct);
        return ping is null
            ? new ProbeOutcome("disabled", "Redis cache is not configured or is disabled")
            : new ProbeOutcome("healthy", null);
    }

    private IReadOnlyDictionary<string, DatabasePoolReport> PoolReport() =>
        pool.Snapshot().ToDictionary(
            pair => pair.Key,
            pair => new DatabasePoolReport(
                pair.Value.Busy, pair.Value.Max, pair.Value.Saturation, pair.Value.Saturated));

    private bool TryEnterProbe(string name, DateTime now)
    {
        lock (_gate)
        {
            var breaker = _breakers[name];
            if (breaker.OpenUntilUtc is not { } until)
                return true;
            if (now < until)
                return false;
            breaker.OpenUntilUtc = null;
            breaker.HalfOpen = true;
            return true;
        }
    }

    private string RecordSuccess(string name)
    {
        lock (_gate)
        {
            var breaker = _breakers[name];
            breaker.Failures = 0;
            breaker.OpenUntilUtc = null;
            breaker.HalfOpen = false;
            return "closed";
        }
    }

    private string RecordFailure(string name, DateTime now)
    {
        lock (_gate)
        {
            var breaker = _breakers[name];
            breaker.Failures++;
            if (breaker.HalfOpen || breaker.Failures >= _failureThreshold)
            {
                breaker.OpenUntilUtc = now + _breakDuration;
                breaker.HalfOpen = false;
                return "open";
            }
            return "closed";
        }
    }

    private string CurrentBreaker(string name)
    {
        lock (_gate)
        {
            var breaker = _breakers[name];
            if (breaker.OpenUntilUtc is { } until && timeProvider.GetUtcNow().UtcDateTime < until)
                return "open";
            return breaker.HalfOpen ? "half_open" : "closed";
        }
    }

    private sealed class Breaker
    {
        public int Failures { get; set; }
        public DateTime? OpenUntilUtc { get; set; }
        public bool HalfOpen { get; set; }
    }

    private sealed record ProbeOutcome(
        string Status,
        string? Detail,
        bool CountsAsFailure = false,
        IReadOnlyDictionary<string, DatabasePoolReport>? Pools = null);
}
