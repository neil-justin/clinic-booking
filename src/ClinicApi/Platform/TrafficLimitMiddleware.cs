using System.Globalization;

namespace ClinicApi.Platform;

/// <summary>Applies per-caller rate limits and a service-wide concurrency limit to every /v1 request.</summary>
public sealed class TrafficLimitMiddleware(
    RequestDelegate next,
    RequestRateLimiter rateLimiter,
    ConcurrencyLimiter concurrencyLimiter,
    IConfiguration configuration)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/v1"))
        {
            await next(context);
            return;
        }

        var caller = TrafficCaller.Key(context.Request);
        if (configuration.GetValue("Traffic:RateLimit:Enabled", true) &&
            !TrafficCaller.IsAnonymousPublicSlotSearch(context.Request))
        {
            var decision = await rateLimiter.AcquireAsync(
                "api",
                caller,
                configuration.GetValue("Traffic:RateLimit:PermitLimit", 600),
                TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Traffic:RateLimit:WindowSeconds", 60))),
                context.RequestAborted);
            if (!decision.Allowed)
            {
                await RejectAsync(
                    context,
                    StatusCodes.Status429TooManyRequests,
                    "rate_limited",
                    "rate limited",
                    "Too many requests. Retry later.",
                    decision.RetryAfterSeconds);
                return;
            }
        }

        if (context.Request.Path.StartsWithSegments("/v1/assistant/messages") &&
            configuration.GetValue("Assistant:RateLimit:Enabled", true))
        {
            var decision = await rateLimiter.AcquireAsync(
                "assistant",
                caller,
                configuration.GetValue("Assistant:RateLimit:PermitLimit", 10),
                TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Assistant:RateLimit:WindowSeconds", 60))),
                context.RequestAborted);
            if (!decision.Allowed)
            {
                await RejectAsync(
                    context,
                    StatusCodes.Status429TooManyRequests,
                    "assistant_rate_limited",
                    "assistant rate limited",
                    "Too many assistant requests. Retry later.",
                    decision.RetryAfterSeconds);
                return;
            }
        }

        if (concurrencyLimiter.Enabled)
        {
            var admission = await concurrencyLimiter.AcquireAsync(context.RequestAborted);
            if (!admission.Admitted)
            {
                await RejectAsync(
                    context,
                    StatusCodes.Status503ServiceUnavailable,
                    "server_busy",
                    "server busy",
                    "The service is at capacity. Retry later.",
                    admission.RetryAfterSeconds);
                return;
            }

            try
            {
                await next(context);
            }
            finally
            {
                if (admission.Lease is not null)
                    await admission.Lease.DisposeAsync();
            }
            return;
        }

        await next(context);
    }

    private static async Task RejectAsync(
        HttpContext context, int statusCode, string code, string title, string detail, int retryAfterSeconds)
    {
        context.Response.Headers.RetryAfter = Math.Max(1, retryAfterSeconds).ToString(CultureInfo.InvariantCulture);
        await Results.Problem(
                statusCode: statusCode,
                title: title,
                detail: detail,
                extensions: new Dictionary<string, object?> { ["code"] = code })
            .ExecuteAsync(context);
    }
}
