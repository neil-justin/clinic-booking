using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace ClinicApi.Platform;

/// <summary>
/// Turns Features:&lt;name&gt; configuration into a stable per-cohort decision, with a kill switch
/// that wins over the percentage.
/// </summary>
public sealed class FeatureFlags(IConfiguration configuration, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public bool IsOn(string feature, string cohortKey)
    {
        if (!configuration.GetValue($"Features:{feature}:Enabled", false))
            return false;

        if (IsExpired(feature))
            return false;

        var percentage = Math.Clamp(configuration.GetValue($"Features:{feature}:Percentage", 0), 0, 100);
        return percentage switch
        {
            0 => false,
            100 => true,
            _ => Bucket(feature, cohortKey) < percentage,
        };
    }

    public int GetInt(string feature, string key, int fallback) =>
        configuration.GetValue($"Features:{feature}:{key}", fallback);

    private bool IsExpired(string feature)
    {
        var expiresOn = configuration[$"Features:{feature}:ExpiresOn"];
        if (string.IsNullOrWhiteSpace(expiresOn))
            return false;
        if (!DateOnly.TryParse(expiresOn, out var expiry))
            return true;
        var today = DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
        return today > expiry;
    }

    // the flag name is hashed too, so two flags do not share a cohort
    public static int Bucket(string feature, string cohortKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{feature}:{cohortKey}"));
        return (int)(BinaryPrimitives.ReadUInt32BigEndian(hash) % 100);
    }
}
