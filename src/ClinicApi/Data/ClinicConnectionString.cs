using Npgsql;

namespace ClinicApi.Data;

/// <summary>
/// Turns the database URL a host injects (postgresql://user:pass@host:port/db?sslmode=...)
/// into the key=value string Npgsql parses; key=value input passes through unchanged.
/// </summary>
public static class ClinicConnectionString
{
    public static string Normalize(string value)
    {
        if (!value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        var url = new Uri(value);
        var credentials = url.UserInfo.Split(':', 2);
        var options = url.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .ToDictionary(pair => pair[0], pair => pair[1], StringComparer.OrdinalIgnoreCase);

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = url.Host,
            Port = url.IsDefaultPort ? 5432 : url.Port,
            Database = url.AbsolutePath.TrimStart('/'),
            Username = Uri.UnescapeDataString(credentials[0]),
            Password = credentials.Length > 1 ? Uri.UnescapeDataString(credentials[1]) : null,
        };

        // only sslmode carries meaning Npgsql must keep; hosts append other options it would reject
        if (options.TryGetValue("sslmode", out var sslMode))
        {
            builder.SslMode = sslMode.ToLowerInvariant() switch
            {
                "disable" => SslMode.Disable,
                "allow" => SslMode.Allow,
                "prefer" => SslMode.Prefer,
                "require" => SslMode.Require,
                "verify-ca" => SslMode.VerifyCA,
                "verify-full" => SslMode.VerifyFull,
                _ => throw new ArgumentException($"Unsupported sslmode '{sslMode}'.", nameof(value)),
            };
        }

        return builder.ConnectionString;
    }
}
