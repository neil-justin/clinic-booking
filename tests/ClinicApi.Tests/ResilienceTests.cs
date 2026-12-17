using System.Net;
using ClinicApi;
using ClinicApi.Platform;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Polly.Timeout;

namespace ClinicApi.Tests;

public class ResilienceTests
{
    [Fact]
    public async Task RetriesTransientFailuresThenSucceeds()
    {
        var calls = 0;
        var handler = new StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(calls < 3
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK));
        });
        using var client = Client(handler);

        var response = await client.GetAsync("http://upstream.test/value");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task StopsAfterBoundedRetries()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using var client = Client(handler);

        var response = await client.GetAsync("http://upstream.test/value");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task AttemptTimeout_CancelsSlowDependency()
    {
        var handler = new StubHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = Client(handler);

        await Assert.ThrowsAsync<TimeoutRejectedException>(() => client.GetAsync("http://upstream.test/value"));
    }

    [Fact]
    public async Task CircuitBreaker_OpensAfterRepeatedFailures()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using var client = Client(handler, maxRetries: 1, minimumThroughput: 4);

        await client.GetAsync("http://upstream.test/value");
        await client.GetAsync("http://upstream.test/value");

        var callsBeforeOpen = handler.Calls;
        await Assert.ThrowsAnyAsync<Exception>(() => client.GetAsync("http://upstream.test/value"));
        Assert.Equal(4, callsBeforeOpen);
        Assert.Equal(callsBeforeOpen, handler.Calls);
    }

    private static HttpClient Client(StubHandler handler, int maxRetries = 2, int minimumThroughput = 100)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Resilience:RequestTimeoutMs"] = "1000",
                ["Resilience:AttemptTimeoutMs"] = "100",
                ["Resilience:TotalTimeoutMs"] = "500",
                ["Resilience:MaxRetryAttempts"] = maxRetries.ToString(),
                ["Resilience:RetryDelayMs"] = "10",
                ["Resilience:CircuitBreakerFailureRatio"] = "0.5",
                ["Resilience:CircuitBreakerMinimumThroughput"] = minimumThroughput.ToString(),
                ["Resilience:CircuitBreakerSamplingMs"] = "1000",
                ["Resilience:CircuitBreakerBreakMs"] = "500",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddClinicResilience(configuration);
        services.AddHttpClient(Resilience.OutboundClient).ConfigurePrimaryHttpMessageHandler(() => handler);
        var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IHttpClientFactory>().CreateClient(Resilience.OutboundClient);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return handler(request, cancellationToken);
        }
    }
}
