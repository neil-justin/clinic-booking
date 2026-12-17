using ClinicApi;
using ClinicApi.Data;
using Npgsql;

namespace ClinicApi.Tests;

public class ClinicConnectionStringTests
{
    [Fact]
    public void PostgresUrl_BecomesKeyValueWithTheSameConnectionDetails()
    {
        var normalized = ClinicConnectionString.Normalize(
            "postgresql://clinic:secret@dpg-abc-a:5432/clinic");

        var parsed = new NpgsqlConnectionStringBuilder(normalized);

        Assert.Equal("dpg-abc-a", parsed.Host);
        Assert.Equal(5432, parsed.Port);
        Assert.Equal("clinic", parsed.Database);
        Assert.Equal("clinic", parsed.Username);
        Assert.Equal("secret", parsed.Password);
    }

    [Fact]
    public void KeyValueInput_IsReturnedUnchanged()
    {
        const string original = "Host=localhost;Database=clinic;Username=clinic;Password=clinic";

        Assert.Equal(original, ClinicConnectionString.Normalize(original));
    }

    [Fact]
    public void PercentEncodedPassword_IsDecoded()
    {
        var normalized = ClinicConnectionString.Normalize(
            "postgres://clinic:p%40ss%2Fword@db:5432/clinic");

        Assert.Equal("p@ss/word", new NpgsqlConnectionStringBuilder(normalized).Password);
    }

    [Fact]
    public void UrlWithoutPort_FallsBackToThePostgresDefault()
    {
        var normalized = ClinicConnectionString.Normalize("postgres://clinic:secret@db/clinic");

        Assert.Equal(5432, new NpgsqlConnectionStringBuilder(normalized).Port);
    }

    [Fact]
    public void RequiredTlsInTheUrl_IsCarriedIntoTheKeyValueString()
    {
        var normalized = ClinicConnectionString.Normalize(
            "postgresql://clinic:secret@ep-cool-1234.eu-central-1.aws.neon.tech/clinic?sslmode=require&channel_binding=require");

        Assert.Equal(SslMode.Require, new NpgsqlConnectionStringBuilder(normalized).SslMode);
    }

    [Fact]
    public void UnknownSslMode_IsRejectedInsteadOfSilentlyDowngraded()
    {
        Assert.Throws<ArgumentException>(() => ClinicConnectionString.Normalize(
            "postgresql://clinic:secret@db/clinic?sslmode=preffered"));
    }
}
