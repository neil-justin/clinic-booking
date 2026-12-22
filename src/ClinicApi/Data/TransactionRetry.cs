using Npgsql;

namespace ClinicApi.Data;

/// <summary>Retries a database attempt on Postgres serialization failure or deadlock.</summary>
public static class TransactionRetry
{
    public const int DefaultMaxAttempts = 3;

    public static async Task<T> RunAsync<T>(
        Func<Task<T>> attempt,
        Action reset,
        CancellationToken ct = default)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                return await attempt();
            }
            catch (Exception ex) when (tries < DefaultMaxAttempts && IsRetryable(ex))
            {
                reset();
                await Task.Delay(TimeSpan.FromMilliseconds(20 * tries), ct);
            }
        }
    }

    public static bool IsRetryable(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException { SqlState: "40001" or "40P01" })
                return true;
        }

        return false;
    }
}
