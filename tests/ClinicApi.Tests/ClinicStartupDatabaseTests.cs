using ClinicApi.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace ClinicApi.Tests;

public class ClinicStartupDatabaseTests
{
    [Fact]
    public void Create_UsesStartupTimeoutForColdDatabaseWakeUp()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Clinic"] = "Host=localhost;Database=clinic;Username=clinic;Password=clinic;Timeout=2",
            ["Resilience:DatabaseTimeoutSeconds"] = "2",
            ["Resilience:StartupDatabaseTimeoutSeconds"] = "30",
        }).Build();

        using var database = ClinicStartupDatabase.Create(configuration);
        var connectionString = new NpgsqlConnectionStringBuilder(database.Database.GetConnectionString());

        Assert.Equal(30, connectionString.Timeout);
        Assert.Equal(1, connectionString.MaxPoolSize);
        Assert.Equal("clinic", connectionString.Database);
    }
}
