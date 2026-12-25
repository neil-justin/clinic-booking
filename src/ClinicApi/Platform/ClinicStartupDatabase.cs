using ClinicApi.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace ClinicApi.Platform;

/// <summary>Builds the startup migration context, which may wait for a cold database wake-up.</summary>
public static class ClinicStartupDatabase
{
    public const int DefaultConnectTimeoutSeconds = 30;

    public static ClinicDbContext Create(IConfiguration configuration)
    {
        var configured = configuration.GetConnectionString("Clinic")
            ?? throw new InvalidOperationException("ConnectionStrings:Clinic is not configured.");
        var timeoutSeconds = Math.Max(
            1,
            configuration.GetValue("Resilience:StartupDatabaseTimeoutSeconds", DefaultConnectTimeoutSeconds));
        var connectionString = new NpgsqlConnectionStringBuilder(ClinicConnectionString.Normalize(configured))
        {
            Timeout = timeoutSeconds,
            CommandTimeout = timeoutSeconds,
            MaxPoolSize = 1,
        };
        var options = new DbContextOptionsBuilder<ClinicDbContext>()
            .UseNpgsql(connectionString.ConnectionString, npgsql => npgsql.UseVector())
            .Options;
        return new ClinicDbContext(options);
    }
}
