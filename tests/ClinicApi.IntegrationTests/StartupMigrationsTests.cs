using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Testcontainers.PostgreSql;

namespace ClinicApi.IntegrationTests;

public sealed class StartupMigrationsTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("pgvector/pgvector:pg19").Build();
    private readonly List<WebApplicationFactory<Program>> _hosts = [];

    public Task InitializeAsync() => _postgres.StartAsync();

    public async Task DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            host.Dispose();
        }

        await _postgres.DisposeAsync();
    }

    private WebApplicationFactory<Program> CreateHost()
    {
        var host = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) =>
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Clinic"] = _postgres.GetConnectionString(),
                    ["Outbox:Enabled"] = "false",
                    ["Retention:Enabled"] = "false",
                    ["Archive:Enabled"] = "false",
                    ["Auth:SigningKey"] = TestAuth.SigningKey,
                }));
        });

        _hosts.Add(host);
        return host;
    }

    [Fact]
    public async Task TwoInstancesStartingTogether_BothServeOnceTheSchemaIsMigrated()
    {
        var first = CreateHost();
        var second = CreateHost();

        await Task.WhenAll(Task.Run(() => first.Services), Task.Run(() => second.Services));

        using var firstClient = first.CreateClient();
        using var secondClient = second.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await firstClient.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await secondClient.GetAsync("/health")).StatusCode);
    }
}
