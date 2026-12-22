using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace ClinicApi.IntegrationTests;

public class RequestDeadlineTests
{
    [Fact]
    public async Task SlowDatabase_IsCutOffAtRequestDeadline()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var clients = new List<TcpClient>();
        using var stop = new CancellationTokenSource();
        var accepting = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    clients.Add(await listener.AcceptTcpClientAsync(stop.Token));
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        });

        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) =>
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Database:MigrateOnStartup"] = "false",
                    ["ConnectionStrings:Clinic"] = $"Host=127.0.0.1;Port={port};Database=x;Username=x;Password=x",
                    ["Outbox:Enabled"] = "false",
                    ["Retention:Enabled"] = "false",
                    ["Archive:Enabled"] = "false",
                    ["Auth:SigningKey"] = TestAuth.SigningKey,
                    ["Resilience:RequestTimeoutMs"] = "1000",
                    ["Resilience:DatabaseTimeoutSeconds"] = "1",
                }));
        });
        var client = factory.CreateClient();
        (await client.GetAsync("/health")).EnsureSuccessStatusCode();
        var warmup = await client.GetAsync("/v1/slots?date=2026-12-24");
        Assert.Equal(HttpStatusCode.GatewayTimeout, warmup.StatusCode);
        var clock = Stopwatch.StartNew();

        var response = await client.GetAsync("/v1/slots?date=2026-12-24");

        clock.Stop();
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.InRange(clock.ElapsedMilliseconds, 300, 3000);

        stop.Cancel();
        listener.Stop();
        foreach (var connected in clients)
            connected.Dispose();
        await accepting;
    }
}
