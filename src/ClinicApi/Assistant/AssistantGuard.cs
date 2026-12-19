namespace ClinicApi.Assistant;

/// <summary>Tracks each caller's assistant token spend for the current UTC day.</summary>
public sealed class AssistantBudget(IConfiguration configuration, TimeProvider timeProvider)
{
    private readonly int _dailyTokenLimit = configuration.GetValue("Assistant:DailyTokenLimit", 5000);
    private readonly object _gate = new();
    private readonly Dictionary<string, (DateOnly Day, int Used)> _usage = new();

    public bool IsExhausted(string caller) => Remaining(caller) <= 0;

    public int Remaining(string caller)
    {
        if (_dailyTokenLimit <= 0)
            return int.MaxValue;
        lock (_gate)
        {
            var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
            return _usage.TryGetValue(caller, out var entry) && entry.Day == today
                ? Math.Max(0, _dailyTokenLimit - entry.Used)
                : _dailyTokenLimit;
        }
    }

    public void Record(string caller, int tokens)
    {
        if (_dailyTokenLimit <= 0 || tokens <= 0)
            return;
        lock (_gate)
        {
            var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
            var used = _usage.TryGetValue(caller, out var entry) && entry.Day == today ? entry.Used : 0;
            _usage[caller] = (today, used + tokens);
        }
    }

    public TimeSpan TimeUntilReset()
    {
        var now = timeProvider.GetUtcNow();
        return new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero) - now;
    }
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
