using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ClinicApi.Platform;

public sealed record DatabasePoolState(int Busy, int Max, double Saturation, bool Saturated);

/// <summary>Tracks checked-out EF connections and reports per-role pool saturation.</summary>
public sealed class DatabasePoolMonitor
{
    public const string Writer = "writer";
    public const string Reader = "reader";

    private readonly object _gate = new();
    private readonly int _max;
    private readonly double _saturationRatio;
    private readonly Dictionary<string, int> _busy = new()
    {
        [Writer] = 0,
        [Reader] = 0,
    };

    public DatabasePoolMonitor(IConfiguration configuration)
    {
        _max = Math.Max(1, configuration.GetValue("Resilience:DatabasePoolMaxSize", 20));
        _saturationRatio = Math.Clamp(
            configuration.GetValue("Resilience:DatabasePoolSaturationRatio", 0.8), 0.01, 1.0);
    }

    public void Opened(string pool)
    {
        lock (_gate)
            _busy[pool]++;
    }

    public void Closed(string pool)
    {
        lock (_gate)
        {
            if (_busy[pool] > 0)
                _busy[pool]--;
        }
    }

    public IReadOnlyDictionary<string, DatabasePoolState> Snapshot()
    {
        lock (_gate)
        {
            var threshold = Math.Max(1, (int)Math.Ceiling(_max * _saturationRatio));
            return new Dictionary<string, DatabasePoolState>
            {
                [Writer] = State(_busy[Writer], threshold),
                [Reader] = State(_busy[Reader], threshold),
            };
        }

        DatabasePoolState State(int busy, int threshold) =>
            new(busy, _max, Math.Round((double)busy / _max, 3), busy >= threshold);
    }
}

/// <summary>Lets the pool monitor see a context's logical connection lease.</summary>
public sealed class DatabasePoolLeaseInterceptor(DatabasePoolMonitor monitor, string pool)
    : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
        monitor.Opened(pool);

    public override Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        monitor.Opened(pool);
        return Task.CompletedTask;
    }

    public override void ConnectionClosed(DbConnection connection, ConnectionEndEventData eventData) =>
        monitor.Closed(pool);

    public override Task ConnectionClosedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData)
    {
        monitor.Closed(pool);
        return Task.CompletedTask;
    }
}
