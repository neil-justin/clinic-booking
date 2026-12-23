namespace ClinicApi.Domain;

/// <summary>Tokens one assistant caller spent on one UTC day, shared by every replica.</summary>
public sealed record AssistantDailyUsage(string Caller, DateOnly DayUtc, int UsedTokens);
