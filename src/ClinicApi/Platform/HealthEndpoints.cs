using System.Text.Json;

namespace ClinicApi.Platform;

public static class HealthEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app, string version)
    {
        IResult Live() => Results.Json(new { status = "ok", version }, JsonOptions);
        app.MapGet("/health", Live);
        app.MapGet("/health/live", Live);
        app.MapGet("/health/ready", async (DependencyReadiness readiness, CancellationToken ct) =>
        {
            var report = await readiness.CheckAsync(version, ct);
            var statusCode = report.Status == "ready"
                ? StatusCodes.Status200OK
                : StatusCodes.Status503ServiceUnavailable;
            return Results.Json(report, JsonOptions, statusCode: statusCode);
        });
        return app;
    }
}
