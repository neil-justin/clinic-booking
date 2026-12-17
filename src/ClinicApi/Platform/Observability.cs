using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Formatting.Json;

namespace ClinicApi.Platform;

public static class Observability
{
    public const string ServiceName = "clinic-booking-api";

    public static WebApplicationBuilder AddClinicObservability(this WebApplicationBuilder builder)
    {
        var hasOtlpEndpoint = !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
        var serviceName = builder.Configuration["OTEL_SERVICE_NAME"] is { Length: > 0 } configured
            ? configured
            : ServiceName;

        builder.Services.AddSerilog((services, configuration) =>
        {
            configuration
                .ReadFrom.Configuration(builder.Configuration)
                .ReadFrom.Services(services)
                .Enrich.FromLogContext()
                .WriteTo.Console(new JsonFormatter());

            if (hasOtlpEndpoint)
                configuration.WriteTo.OpenTelemetry();
        });

        var telemetry = builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddNpgsql())
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddNpgsqlInstrumentation()
                .AddMeter(ClinicMetrics.MeterName));

        if (hasOtlpEndpoint)
            telemetry.UseOtlpExporter();

        return builder;
    }

    public static WebApplication UseClinicObservability(this WebApplication app)
    {
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseSerilogRequestLogging(options =>
        {
            options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
            {
                if (httpContext.Items[CorrelationIdMiddleware.ItemKey] is string correlationId)
                    diagnosticContext.Set(CorrelationIdMiddleware.ItemKey, correlationId);
            };
        });

        return app;
    }
}
