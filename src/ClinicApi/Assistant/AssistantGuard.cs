using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Assistant;

/// <summary>Tracks each caller's assistant token spend for the current UTC day.</summary>
public sealed class AssistantBudget(ClinicDbContext db, IConfiguration configuration, TimeProvider timeProvider)
{
    private readonly int _dailyTokenLimit = configuration.GetValue("Assistant:DailyTokenLimit", 5000);

    public async Task<bool> IsExhaustedAsync(string caller, CancellationToken ct) =>
        await RemainingAsync(caller, ct) <= 0;

    public async Task<int> RemainingAsync(string caller, CancellationToken ct)
    {
        if (_dailyTokenLimit <= 0)
            return int.MaxValue;
        var today = Today();
        var used = await db.AssistantDailyUsage.AsNoTracking()
            .Where(usage => usage.Caller == caller && usage.DayUtc == today)
            .Select(usage => (int?)usage.UsedTokens)
            .SingleOrDefaultAsync(ct)
            .WaitAsync(ct);
        return Math.Max(0, _dailyTokenLimit - used.GetValueOrDefault());
    }

    public async Task RecordAsync(string caller, int tokens, CancellationToken ct)
    {
        if (_dailyTokenLimit <= 0 || tokens <= 0)
            return;
        var today = Today();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "AssistantDailyUsage" ("Caller", "DayUtc", "UsedTokens")
            VALUES ({caller}, {today}, {tokens})
            ON CONFLICT ("Caller", "DayUtc")
            DO UPDATE SET "UsedTokens" = "AssistantDailyUsage"."UsedTokens" + EXCLUDED."UsedTokens"
            """, ct).WaitAsync(ct);
    }

    public TimeSpan TimeUntilReset()
    {
        var now = timeProvider.GetUtcNow();
        return new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero) - now;
    }

    private DateOnly Today() => DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
}

/// <summary>Keys assistant rate limits and budgets by the authenticated user.</summary>
public static class AssistantCaller
{
    public static string Key(HttpRequest request)
    {
        var subject = request.HttpContext.User.FindFirst("sub")?.Value;
        if (!string.IsNullOrWhiteSpace(subject))
            return subject;
        return request.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }
}
