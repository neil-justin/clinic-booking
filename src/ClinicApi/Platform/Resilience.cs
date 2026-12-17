using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace ClinicApi.Platform;

public sealed class ResilienceOptions
{
    public int RequestTimeoutMs { get; set; } = 3000;
    public int DatabaseTimeoutSeconds { get; set; } = 2;
    public int AttemptTimeoutMs { get; set; } = 1000;
    public int TotalTimeoutMs { get; set; } = 3000;
    public int MaxRetryAttempts { get; set; } = 2;
    public int RetryDelayMs { get; set; } = 100;
    public double CircuitBreakerFailureRatio { get; set; } = 0.5;
    public int CircuitBreakerMinimumThroughput { get; set; } = 4;
    public int CircuitBreakerSamplingMs { get; set; } = 10000;
    public int CircuitBreakerBreakMs { get; set; } = 5000;
}

public static class Resilience
{
    public const string OutboundClient = "ClinicOutbound";

    public static IServiceCollection AddClinicResilience(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection("Resilience").Get<ResilienceOptions>() ?? new ResilienceOptions();

        services.AddRequestTimeouts(timeouts =>
        {
            timeouts.DefaultPolicy = new RequestTimeoutPolicy
            {
                Timeout = TimeSpan.FromMilliseconds(options.RequestTimeoutMs),
                TimeoutStatusCode = StatusCodes.Status504GatewayTimeout,
            };
        });

        services.AddHttpClient(OutboundClient)
            .AddStandardResilienceHandler(standard =>
            {
                standard.AttemptTimeout.Timeout = TimeSpan.FromMilliseconds(options.AttemptTimeoutMs);
                standard.TotalRequestTimeout.Timeout = TimeSpan.FromMilliseconds(options.TotalTimeoutMs);
                standard.Retry.MaxRetryAttempts = options.MaxRetryAttempts;
                standard.Retry.Delay = TimeSpan.FromMilliseconds(options.RetryDelayMs);
                standard.Retry.BackoffType = DelayBackoffType.Exponential;
                standard.Retry.UseJitter = true;
                standard.CircuitBreaker.FailureRatio = options.CircuitBreakerFailureRatio;
                standard.CircuitBreaker.MinimumThroughput = options.CircuitBreakerMinimumThroughput;
                standard.CircuitBreaker.SamplingDuration = TimeSpan.FromMilliseconds(options.CircuitBreakerSamplingMs);
                standard.CircuitBreaker.BreakDuration = TimeSpan.FromMilliseconds(options.CircuitBreakerBreakMs);
            });

        return services;
    }
}
