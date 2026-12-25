using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class TrafficLimitTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public TrafficLimitTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task RateLimit_IsSharedAcrossInstances()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Traffic:RateLimit:Enabled"] = "true",
            ["Traffic:RateLimit:PermitLimit"] = "2",
            ["Traffic:RateLimit:WindowSeconds"] = "60",
            ["Traffic:Concurrency:Enabled"] = "false",
        };
        using var firstHost = _factory.CreateHost("Testing", settings);
        using var secondHost = _factory.CreateHost("Testing", settings);
        var token = TestAuth.Token("patient", Guid.NewGuid());
        var first = WithToken(firstHost.CreateClient(), token);
        var second = WithToken(secondHost.CreateClient(), token);

        var firstResponse = await first.GetAsync("/v1/slots?date=2027-03-01");
        var secondResponse = await second.GetAsync("/v1/slots?date=2027-03-01");
        var limited = await first.GetAsync("/v1/slots?date=2027-03-01");

        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("rate_limited", await ProblemCode(limited));
        Assert.True(limited.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task AnonymousPublicSlotSearch_IsExemptFromSharedIpRateLimit()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Traffic:RateLimit:Enabled"] = "true",
            ["Traffic:RateLimit:PermitLimit"] = "1",
            ["Traffic:RateLimit:WindowSeconds"] = "60",
            ["Traffic:Concurrency:Enabled"] = "false",
        };
        using var host = _factory.CreateHost("Testing", settings);
        var client = host.CreateClient();

        var first = await client.GetAsync("/v1/slots?date=2027-03-01");
        var second = await client.GetAsync("/v1/slots?date=2027-03-01");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
    }

    [Fact]
    public async Task AssistantRateLimit_IsSharedAcrossInstances()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Traffic:RateLimit:Enabled"] = "false",
            ["Assistant:RateLimit:Enabled"] = "true",
            ["Assistant:RateLimit:PermitLimit"] = "1",
            ["Assistant:RateLimit:WindowSeconds"] = "60",
            ["Traffic:Concurrency:Enabled"] = "false",
        };
        using var firstHost = _factory.CreateHost("Testing", settings);
        using var secondHost = _factory.CreateHost("Testing", settings);
        var token = TestAuth.Token("patient", Guid.NewGuid());
        var first = WithToken(firstHost.CreateClient(), token);
        var second = WithToken(secondHost.CreateClient(), token);

        var firstResponse = await first.PostAsJsonAsync("/v1/assistant/messages", new { message = "Hi" });
        var limited = await second.PostAsJsonAsync("/v1/assistant/messages", new { message = "Hi" });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("assistant_rate_limited", await ProblemCode(limited));
        Assert.True(limited.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task ConcurrencyLimit_RejectsAcrossInstancesWhenFull()
    {
        var gate = new SlowEndpointGate();
        var settings = new Dictionary<string, string?>
        {
            ["Traffic:RateLimit:Enabled"] = "false",
            ["Traffic:Concurrency:Enabled"] = "true",
            ["Traffic:Concurrency:PermitLimit"] = "1",
            ["Traffic:Concurrency:QueueLimit"] = "0",
        };
        using var firstHost = _factory.CreateHost(
            "Testing", settings, services => SlowEndpointGate.Register(services, gate));
        using var secondHost = _factory.CreateHost("Testing", settings);
        var first = firstHost.CreateClient();
        var second = secondHost.CreateClient();

        var inFlight = first.GetAsync("/v1/test/slow");
        await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
        HttpResponseMessage rejected;
        try
        {
            rejected = await second.GetAsync("/v1/test/slow");
        }
        finally
        {
            gate.Release();
        }

        var slow = await inFlight.WaitAsync(TimeSpan.FromSeconds(10));
        var afterRelease = await first.GetAsync("/v1/test/slow");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, rejected.StatusCode);
        Assert.Equal("server_busy", await ProblemCode(rejected));
        Assert.True(rejected.Headers.Contains("Retry-After"));
        Assert.Equal(HttpStatusCode.OK, slow.StatusCode);
        Assert.Equal(HttpStatusCode.OK, afterRelease.StatusCode);
    }

    [Fact]
    public async Task ConcurrencyLimit_BoundedQueueWaitsThenRejectsOverflow()
    {
        var gate = new SlowEndpointGate();
        var settings = new Dictionary<string, string?>
        {
            ["Traffic:RateLimit:Enabled"] = "false",
            ["Traffic:Concurrency:Enabled"] = "true",
            ["Traffic:Concurrency:PermitLimit"] = "1",
            ["Traffic:Concurrency:QueueLimit"] = "1",
            ["Traffic:Concurrency:QueueTimeoutMs"] = "10000",
            ["Traffic:Concurrency:PollMs"] = "10",
            ["Resilience:RequestTimeoutMs"] = "15000",
        };
        using var firstHost = _factory.CreateHost(
            "Testing", settings, services => SlowEndpointGate.Register(services, gate));
        using var secondHost = _factory.CreateHost(
            "Testing", settings, services => SlowEndpointGate.Register(services, gate));
        var first = firstHost.CreateClient();
        var second = secondHost.CreateClient();
        var overflow = secondHost.CreateClient();

        var inFlight = first.GetAsync("/v1/test/slow");
        await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var queued = second.GetAsync("/v1/test/slow");
            await Task.Delay(300);
            Assert.False(queued.IsCompleted);
            var rejected = await overflow.GetAsync("/v1/test/slow");
            gate.Release();
            var slow = await inFlight.WaitAsync(TimeSpan.FromSeconds(10));
            var admitted = await queued.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(HttpStatusCode.ServiceUnavailable, rejected.StatusCode);
            Assert.Equal("server_busy", await ProblemCode(rejected));
            Assert.True(rejected.Headers.Contains("Retry-After"));
            Assert.Equal(HttpStatusCode.OK, slow.StatusCode);
            Assert.Equal(HttpStatusCode.OK, admitted.StatusCode);
        }
        finally
        {
            gate.Release();
        }
    }

    [Fact]
    public async Task ConcurrencyLimit_QueueTimeoutReturnsServiceUnavailable()
    {
        var gate = new SlowEndpointGate();
        var settings = new Dictionary<string, string?>
        {
            ["Traffic:RateLimit:Enabled"] = "false",
            ["Traffic:Concurrency:Enabled"] = "true",
            ["Traffic:Concurrency:PermitLimit"] = "1",
            ["Traffic:Concurrency:QueueLimit"] = "1",
            ["Traffic:Concurrency:QueueTimeoutMs"] = "100",
            ["Traffic:Concurrency:PollMs"] = "10",
        };
        using var firstHost = _factory.CreateHost(
            "Testing", settings, services => SlowEndpointGate.Register(services, gate));
        using var secondHost = _factory.CreateHost(
            "Testing", settings, services => SlowEndpointGate.Register(services, gate));
        var first = firstHost.CreateClient();
        var second = secondHost.CreateClient();

        var inFlight = first.GetAsync("/v1/test/slow");
        await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
        HttpResponseMessage timedOut;
        try
        {
            timedOut = await second.GetAsync("/v1/test/slow");
        }
        finally
        {
            gate.Release();
        }

        var slow = await inFlight.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.StatusCode);
        Assert.Equal("server_busy", await ProblemCode(timedOut));
        Assert.True(timedOut.Headers.Contains("Retry-After"));
        Assert.Equal(HttpStatusCode.OK, slow.StatusCode);
    }

    private static HttpClient WithToken(HttpClient client, string token)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}

public sealed class SlowEndpointGate
{
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Entered => _entered.Task;

    public void Release() => _release.TrySetResult();

    public static void Register(IServiceCollection services, SlowEndpointGate gate) =>
        services.AddSingleton<IStartupFilter>(new SlowEndpointStartupFilter(gate));

    private async Task HandleAsync(HttpContext context)
    {
        _entered.TrySetResult();
        await _release.Task.WaitAsync(context.RequestAborted);
        await context.Response.WriteAsync("ok");
    }

    private sealed class SlowEndpointStartupFilter(SlowEndpointGate gate) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints => endpoints.MapGet("/v1/test/slow", gate.HandleAsync));
        };
    }
}
