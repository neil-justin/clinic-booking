using StackExchange.Redis;

namespace ClinicApi.Platform;

/// <summary>Parses a Redis URL or StackExchange.Redis configuration without failing on startup.</summary>
public static class RedisConnection
{
    public static ConfigurationOptions Parse(string connection)
    {
        if ((connection.StartsWith("redis://", StringComparison.OrdinalIgnoreCase) ||
             connection.StartsWith("rediss://", StringComparison.OrdinalIgnoreCase)) &&
            Uri.TryCreate(connection, UriKind.Absolute, out var uri))
        {
            var options = new ConfigurationOptions
            {
                Ssl = uri.Scheme == "rediss",
                AbortOnConnectFail = false,
            };
            options.EndPoints.Add(uri.Host, uri.Port > 0 ? uri.Port : 6379);
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                var parts = uri.UserInfo.Split(':', 2);
                if (parts[0].Length > 0)
                    options.User = Uri.UnescapeDataString(parts[0]);
                if (parts.Length > 1)
                    options.Password = Uri.UnescapeDataString(parts[1]);
            }

            return options;
        }

        var parsed = ConfigurationOptions.Parse(connection);
        parsed.AbortOnConnectFail = false;
        return parsed;
    }
}
