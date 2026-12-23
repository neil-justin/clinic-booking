namespace ClinicApi.Security;

/// <summary>Adds baseline browser security headers to every API response.</summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next, IHostEnvironment environment)
{
    public const string HstsValue = "max-age=31536000";
    public const string ApiContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";

    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";

            // Render ends TLS before the request reaches the proxy host, so production sends HSTS too
            if (!environment.IsDevelopment() || context.Request.IsHttps)
                headers["Strict-Transport-Security"] = HstsValue;

            var isPublicSlotSearch = HttpMethods.IsGet(context.Request.Method) &&
                context.Request.Path.StartsWithSegments("/v1/slots") &&
                headers.ContainsKey("Cache-Control");
            if (context.Request.Path.StartsWithSegments("/v1") && !isPublicSlotSearch)
                headers["Cache-Control"] = "no-store";

            // the Scalar UI in Development needs its own scripts and styles
            if (!context.Request.Path.StartsWithSegments("/scalar") &&
                !context.Request.Path.StartsWithSegments("/openapi"))
                headers["Content-Security-Policy"] = ApiContentSecurityPolicy;

            return Task.CompletedTask;
        });

        return next(context);
    }
}
