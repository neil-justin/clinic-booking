using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClinicApi.Api;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace ClinicApi.Platform;

public sealed record SlotSearchQuery(
    DateOnly Date,
    Guid? DoctorId,
    int Page,
    int PageSize,
    DateTime? CutoffUtc = null);

public sealed record SlotSearchResult(
    string Body,
    string ETag,
    long Version,
    bool Stale,
    string CacheStatus);

public sealed record SlotSearchEntry(long Version, string Body, string ETag, DateTime FetchedAtUtc);

/// <summary>
/// Caches one slot-search response per query and version. A booking bumps the Redis version,
/// making older entries unusable; concurrent misses for a key share one database load.
/// </summary>
public sealed class SlotSearchCache
{
    private const string VersionKey = "clinic:slots:version";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IConnectionMultiplexer? _redis;
    private readonly IServiceScopeFactory _scopes;
    private readonly IConfiguration _configuration;
    private readonly ClinicTime _clinicTime;
    private readonly ILogger<SlotSearchCache> _logger;
    private readonly ConcurrentDictionary<string, Lazy<Task<SlotSearchEntry>>> _inflight = new();
    private readonly int _freshSeconds;
    private readonly int _staleSeconds;

    public SlotSearchCache(
        IConnectionMultiplexer? redis,
        IServiceScopeFactory scopes,
        IConfiguration configuration,
        ClinicTime clinicTime,
        ILogger<SlotSearchCache> logger)
    {
        _redis = redis;
        _scopes = scopes;
        _configuration = configuration;
        _clinicTime = clinicTime;
        _logger = logger;
        _freshSeconds = Math.Max(0, configuration.GetValue("Cache:FreshSeconds", 5));
        _staleSeconds = Math.Max(_freshSeconds + 1, configuration.GetValue("Cache:StaleSeconds", 60));
    }

    public string CacheControl =>
        $"public, max-age={_freshSeconds.ToString(CultureInfo.InvariantCulture)}, " +
        $"stale-while-revalidate={Math.Max(0, _staleSeconds - _freshSeconds).ToString(CultureInfo.InvariantCulture)}";

    public string EdgeCacheControl =>
        $"public, max-age={_freshSeconds.ToString(CultureInfo.InvariantCulture)}";

    public async Task<SlotSearchResult> SearchAsync(SlotSearchQuery query, long minVersion, CancellationToken ct)
    {
        var useCache = _redis is not null &&
                       _configuration.GetValue("Cache:Enabled", true) &&
                       query.CutoffUtc is null;
        if (!useCache)
        {
            var loaded = await LoadFromDatabaseAsync(query, 0, ct);
            return new SlotSearchResult(loaded.Body, loaded.ETag, loaded.Version, false, "BYPASS");
        }

        var version = await TryGetVersionAsync();
        if (version is null)
        {
            var loaded = await LoadFromDatabaseAsync(query, 0, ct);
            return new SlotSearchResult(loaded.Body, loaded.ETag, loaded.Version, false, "BYPASS");
        }

        var key = Key(query);
        var cached = await TryGetEntryAsync(key);
        if (cached is not null && cached.Version == version.Value && cached.Version >= minVersion)
        {
            var age = _clinicTime.UtcNow - cached.FetchedAtUtc;
            if (_freshSeconds > 0 && age < TimeSpan.FromSeconds(_freshSeconds))
                return new SlotSearchResult(cached.Body, cached.ETag, cached.Version, false, "HIT");

            RefreshInBackground(key, query, version.Value);
            return new SlotSearchResult(cached.Body, cached.ETag, cached.Version, true, "STALE");
        }

        var entry = await GetOrLoadAsync(key, query, version.Value, ct);
        return new SlotSearchResult(entry.Body, entry.ETag, entry.Version, false, "MISS");
    }

    public Task<TimeSpan?> PingAsync(CancellationToken ct) =>
        _redis is null || !_configuration.GetValue("Cache:Enabled", true)
            ? Task.FromResult<TimeSpan?>(null)
            : PingRedisAsync(ct);

    private async Task<TimeSpan?> PingRedisAsync(CancellationToken ct) =>
        await _redis!.GetDatabase().PingAsync().WaitAsync(ct);

    public async Task<long> InvalidateAsync()
    {
        if (_redis is null)
            return 0;

        try
        {
            return (long)await _redis.GetDatabase().StringIncrementAsync(VersionKey);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            _logger.LogWarning(ex, "Slot search cache invalidation failed.");
            return 0;
        }
    }

    private async Task<SlotSearchEntry> GetOrLoadAsync(
        string key, SlotSearchQuery query, long version, CancellationToken ct)
    {
        var flightKey = $"{key}:v{version.ToString(CultureInfo.InvariantCulture)}";
        var lazy = _inflight.GetOrAdd(
            flightKey,
            _ => new Lazy<Task<SlotSearchEntry>>(() => LoadAndCacheAsync(key, query, version)));
        try
        {
            return await lazy.Value.WaitAsync(ct);
        }
        finally
        {
            if (lazy.IsValueCreated && lazy.Value.IsCompleted)
                _inflight.TryRemove(new KeyValuePair<string, Lazy<Task<SlotSearchEntry>>>(flightKey, lazy));
        }
    }

    private void RefreshInBackground(string key, SlotSearchQuery query, long version)
    {
        var flightKey = $"{key}:refresh:v{version.ToString(CultureInfo.InvariantCulture)}";
        var lazy = _inflight.GetOrAdd(
            flightKey,
            _ => new Lazy<Task<SlotSearchEntry>>(() => LoadAndCacheAsync(key, query, version)));
        _ = Task.Run(async () =>
        {
            try
            {
                await lazy.Value;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Slot search cache refresh failed.");
            }
            finally
            {
                _inflight.TryRemove(new KeyValuePair<string, Lazy<Task<SlotSearchEntry>>>(flightKey, lazy));
            }
        });
    }

    private async Task<SlotSearchEntry> LoadAndCacheAsync(string key, SlotSearchQuery query, long version)
    {
        // shared load outlives one request; the database command timeout bounds it
        var entry = await LoadFromDatabaseAsync(query, version, CancellationToken.None);
        await TrySetEntryAsync(key, entry);
        return entry;
    }

    private async Task<SlotSearchEntry> LoadFromDatabaseAsync(
        SlotSearchQuery query, long version, CancellationToken ct)
    {
        var scope = _scopes.CreateAsyncScope();
        Exception? failure = null;
        try
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicReadDbContext>();
            var slots = db.Slots.AsNoTracking()
                .Where(slot => !slot.IsBooked)
                .OnDate(query.Date, _clinicTime);
            if (query.DoctorId is { } doctorId)
                slots = slots.Where(slot => slot.DoctorId == doctorId);
            if (query.CutoffUtc is { } cutoff)
                slots = slots.NotBefore(cutoff);

            ClinicMetrics.SlotSearchDbLoads.Add(
                1,
                new KeyValuePair<string, object?>(
                    "slot_date", query.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

            var total = await slots.CountAsync(ct).WaitAsync(ct);
            var items = await slots
                .OrderBy(slot => slot.StartsAtUtc)
                .Skip((query.Page - 1) * query.PageSize)
                .Take(query.PageSize)
                .Select(slot => new SlotResponse(slot.Id, slot.DoctorId, slot.StartsAtUtc))
                .ToListAsync(ct)
                .WaitAsync(ct);
            var body = JsonSerializer.Serialize(
                new PagedResponse<SlotResponse>(items, query.Page, query.PageSize, total), JsonOptions);
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(body));
            var etag = $"\"{Convert.ToHexString(hash).ToLowerInvariant()}\"";
            return new SlotSearchEntry(version, body, etag, _clinicTime.UtcNow);
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            try
            {
                await scope.DisposeAsync();
            }
            catch (InvalidOperationException) when (failure is not null)
            {
                // the failed connect is still being torn down; keep the original timeout/error
            }
        }
    }

    private async Task<long?> TryGetVersionAsync()
    {
        try
        {
            return (long)await _redis!.GetDatabase().StringIncrementAsync(VersionKey, 0);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            _logger.LogWarning(ex, "Slot search cache version read failed; bypassing cache.");
            return null;
        }
    }

    private async Task<SlotSearchEntry?> TryGetEntryAsync(string key)
    {
        try
        {
            var value = await _redis!.GetDatabase().StringGetAsync(key);
            return value.IsNullOrEmpty
                ? null
                : JsonSerializer.Deserialize<SlotSearchEntry>(value.ToString(), JsonOptions);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or JsonException)
        {
            _logger.LogWarning(ex, "Slot search cache read failed.");
            return null;
        }
    }

    private async Task TrySetEntryAsync(string key, SlotSearchEntry entry)
    {
        try
        {
            await _redis!.GetDatabase().StringSetAsync(
                key,
                JsonSerializer.Serialize(entry, JsonOptions),
                TimeSpan.FromSeconds(_staleSeconds));
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            _logger.LogWarning(ex, "Slot search cache write failed.");
        }
    }

    private string Key(SlotSearchQuery query) =>
        $"clinic:slots:search:{_clinicTime.TimeZone.Id}:{query.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}:" +
        $"{query.DoctorId?.ToString("N") ?? "all"}:" +
        $"{query.Page.ToString(CultureInfo.InvariantCulture)}:" +
        $"{query.PageSize.ToString(CultureInfo.InvariantCulture)}";
}
