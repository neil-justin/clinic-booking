using StackExchange.Redis;

namespace ClinicApi.Platform;

/// <summary>Keys traffic limits and assistant budgets by the authenticated user, or client address when anonymous.</summary>
public static class TrafficCaller
{
    public static string? Subject(HttpRequest request) =>
        request.HttpContext.User.FindFirst("sub")?.Value;

    public static string Key(HttpRequest request)
    {
        var subject = Subject(request);
        if (!string.IsNullOrWhiteSpace(subject))
            return subject;
        return request.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    public static bool IsAnonymousPublicSlotSearch(HttpRequest request) =>
        string.IsNullOrWhiteSpace(Subject(request)) &&
        (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) &&
        request.Path.StartsWithSegments("/v1/slots");
}

public sealed record RateLimitDecision(bool Allowed, int RetryAfterSeconds);

/// <summary>Counts requests per caller in fixed windows shared through Redis, with an in-process fallback.</summary>
public sealed class RequestRateLimiter
{
    private const string FixedWindowScript = """
        local count = redis.call('INCR', KEYS[1])
        if count == 1 then
          redis.call('PEXPIRE', KEYS[1], ARGV[1])
        end
        if count > tonumber(ARGV[2]) then
          local ttl = redis.call('PTTL', KEYS[1])
          if ttl < 0 then ttl = tonumber(ARGV[1]) end
          return ttl
        end
        return -1
        """;

    private readonly IConnectionMultiplexer? _redis;
    private readonly TimeProvider _time;
    private readonly ILogger<RequestRateLimiter> _logger;
    private readonly object _localGate = new();
    private readonly Dictionary<string, LocalWindow> _local = new();

    public RequestRateLimiter(
        IConnectionMultiplexer? redis,
        TimeProvider time,
        ILogger<RequestRateLimiter> logger)
    {
        _redis = redis;
        _time = time;
        _logger = logger;
    }

    public async Task<RateLimitDecision> AcquireAsync(
        string policy, string caller, int permitLimit, TimeSpan window, CancellationToken ct = default)
    {
        if (permitLimit <= 0 || window <= TimeSpan.Zero)
            return new RateLimitDecision(true, 0);

        var key = $"clinic:traffic:rate:{policy}:{caller}";
        var windowMs = Math.Max(1, (long)Math.Ceiling(window.TotalMilliseconds));
        if (_redis is not null)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var deniedMs = (long)await _redis.GetDatabase()
                    .ScriptEvaluateAsync(FixedWindowScript, new RedisKey[] { key }, new RedisValue[] { windowMs, permitLimit })
                    .ConfigureAwait(false);
                return deniedMs < 0
                    ? new RateLimitDecision(true, 0)
                    : new RateLimitDecision(false, RetryAfterSeconds(deniedMs));
            }
            catch (Exception ex) when (ex is RedisException or TimeoutException)
            {
                _logger.LogWarning(ex, "Redis rate limit failed; using the in-process window.");
            }
        }

        return AcquireLocal(key, permitLimit, window);
    }

    private RateLimitDecision AcquireLocal(string key, int permitLimit, TimeSpan window)
    {
        var now = _time.GetUtcNow();
        lock (_localGate)
        {
            if (!_local.TryGetValue(key, out var entry) || entry.ResetAtUtc <= now)
            {
                _local[key] = new LocalWindow(1, now + window);
                PruneLocal(now);
                return new RateLimitDecision(true, 0);
            }
            if (entry.Count >= permitLimit)
                return new RateLimitDecision(false, RetryAfterSeconds((long)Math.Ceiling((entry.ResetAtUtc - now).TotalMilliseconds)));
            _local[key] = entry with { Count = entry.Count + 1 };
            return new RateLimitDecision(true, 0);
        }
    }

    private void PruneLocal(DateTimeOffset now)
    {
        if (_local.Count <= 1024)
            return;
        var expired = _local.Where(pair => pair.Value.ResetAtUtc <= now).Select(pair => pair.Key).ToList();
        foreach (var key in expired)
            _local.Remove(key);
    }

    private static int RetryAfterSeconds(long milliseconds) =>
        (int)Math.Max(1, Math.Ceiling(Math.Max(0, milliseconds) / 1000.0));

    private readonly record struct LocalWindow(int Count, DateTimeOffset ResetAtUtc);
}

public sealed record ConcurrencyAdmission(bool Admitted, IAsyncDisposable? Lease, int RetryAfterSeconds);

/// <summary>
/// Limits in-flight /v1 requests across replicas with expiring Redis leases; overflow waits in a
/// bounded queue, then returns 503 with Retry-After.
/// </summary>
public sealed class ConcurrencyLimiter
{
    private const string LeaseKey = "clinic:traffic:concurrency:leases";
    private const string AcquireScript = """
        local now = tonumber(ARGV[1])
        local expires = tonumber(ARGV[2])
        local limit = tonumber(ARGV[3])
        local token = ARGV[4]
        redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', now)
        if redis.call('ZCARD', KEYS[1]) >= limit then
          return 0
        end
        redis.call('ZADD', KEYS[1], expires, token)
        redis.call('PEXPIREAT', KEYS[1], expires + 5000)
        return 1
        """;
    private const string ReleaseScript = "return redis.call('ZREM', KEYS[1], ARGV[1])";

    private readonly IConnectionMultiplexer? _redis;
    private readonly TimeProvider _time;
    private readonly ILogger<ConcurrencyLimiter> _logger;
    private readonly SemaphoreSlim _local;
    private readonly int _permitLimit;
    private readonly int _queueLimit;
    private readonly TimeSpan _queueTimeout;
    private readonly int _pollMs;
    private readonly TimeSpan _leaseTtl;
    private int _waiting;

    public ConcurrencyLimiter(
        IConnectionMultiplexer? redis,
        TimeProvider time,
        IConfiguration configuration,
        ILogger<ConcurrencyLimiter> logger)
    {
        _redis = redis;
        _time = time;
        _logger = logger;
        Enabled = configuration.GetValue("Traffic:Concurrency:Enabled", true);
        _permitLimit = Math.Max(1, configuration.GetValue("Traffic:Concurrency:PermitLimit", 64));
        _queueLimit = Math.Max(0, configuration.GetValue("Traffic:Concurrency:QueueLimit", 16));
        _queueTimeout = TimeSpan.FromMilliseconds(Math.Max(0, configuration.GetValue("Traffic:Concurrency:QueueTimeoutMs", 2000)));
        _pollMs = Math.Max(1, configuration.GetValue("Traffic:Concurrency:PollMs", 25));
        _leaseTtl = TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Traffic:Concurrency:LeaseSeconds", 35)));
        _local = new SemaphoreSlim(_permitLimit, _permitLimit);
    }

    public bool Enabled { get; }

    public async Task<ConcurrencyAdmission> AcquireAsync(CancellationToken ct = default)
    {
        if (_redis is not null)
        {
            try
            {
                return await AcquireRedisAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is RedisException or TimeoutException)
            {
                _logger.LogWarning(ex, "Redis concurrency limit failed; using the in-process limit.");
            }
        }

        return await AcquireLocalAsync(ct).ConfigureAwait(false);
    }

    private async Task<ConcurrencyAdmission> AcquireRedisAsync(CancellationToken ct)
    {
        var token = await TryRedisAcquireAsync(ct).ConfigureAwait(false);
        if (token is not null)
            return Admitted(new RedisLease(_redis!, token, _logger));
        if (!TryEnterQueue())
            return Rejected();
        try
        {
            var deadline = _time.GetUtcNow() + _queueTimeout;
            while (true)
            {
                var remaining = deadline - _time.GetUtcNow();
                if (remaining <= TimeSpan.Zero)
                    return Rejected();
                var delay = remaining < TimeSpan.FromMilliseconds(_pollMs) ? remaining : TimeSpan.FromMilliseconds(_pollMs);
                await Task.Delay(delay, _time, ct).ConfigureAwait(false);
                token = await TryRedisAcquireAsync(ct).ConfigureAwait(false);
                if (token is not null)
                    return Admitted(new RedisLease(_redis!, token, _logger));
            }
        }
        finally
        {
            Interlocked.Decrement(ref _waiting);
        }
    }

    private async Task<string?> TryRedisAcquireAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        var expires = now + (long)_leaseTtl.TotalMilliseconds;
        var token = Guid.NewGuid().ToString("N");
        var acquired = await _redis!.GetDatabase()
            .ScriptEvaluateAsync(
                AcquireScript,
                new RedisKey[] { LeaseKey },
                new RedisValue[] { now, expires, _permitLimit, token })
            .ConfigureAwait(false);
        return (long)acquired == 1 ? token : null;
    }

    private async Task<ConcurrencyAdmission> AcquireLocalAsync(CancellationToken ct)
    {
        if (_local.Wait(0))
            return Admitted(new LocalLease(_local));
        if (!TryEnterQueue())
            return Rejected();
        try
        {
            var acquired = await _local.WaitAsync(_queueTimeout, ct).ConfigureAwait(false);
            return acquired ? Admitted(new LocalLease(_local)) : Rejected();
        }
        finally
        {
            Interlocked.Decrement(ref _waiting);
        }
    }

    private bool TryEnterQueue()
    {
        if (Interlocked.Increment(ref _waiting) <= _queueLimit)
            return true;
        Interlocked.Decrement(ref _waiting);
        return false;
    }

    private static ConcurrencyAdmission Admitted(IAsyncDisposable lease) => new(true, lease, 0);

    private static ConcurrencyAdmission Rejected() => new(false, null, 1);

    private sealed class RedisLease(IConnectionMultiplexer redis, string token, ILogger logger) : IAsyncDisposable
    {
        private int _released;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
                return;
            try
            {
                await redis.GetDatabase()
                    .ScriptEvaluateAsync(ReleaseScript, new RedisKey[] { LeaseKey }, new RedisValue[] { token })
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is RedisException or TimeoutException)
            {
                logger.LogWarning(ex, "Releasing the Redis concurrency lease failed; it expires on its own.");
            }
        }
    }

    private sealed class LocalLease(SemaphoreSlim semaphore) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                semaphore.Release();
            return ValueTask.CompletedTask;
        }
    }
}
