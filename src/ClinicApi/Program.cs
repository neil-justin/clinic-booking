using System.Globalization;
using ClinicApi;
using ClinicApi.Api;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddSingleton<FeatureFlags>();
builder.AddClinicObservability();

// Render kills 30s after SIGTERM; finish in-flight requests with headroom before that
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(20));

// read through DI so hosts and tests that supply the connection string after Program starts still land
builder.Services.AddDbContext<ClinicDbContext>((services, options) =>
    options.UseNpgsql(ClinicConnectionString.Normalize(
        services.GetRequiredService<IConfiguration>().GetConnectionString("Clinic")
            ?? throw new InvalidOperationException("ConnectionStrings:Clinic is not configured."))));

var app = builder.Build();

app.UseClinicObservability();
app.UseExceptionHandler();
app.UseStatusCodePages();

// a retirement date turns every v1 response into a deprecation notice; unset means v1 is current
if (app.Configuration["Api:Sunset"] is { } sunsetText)
{
    if (!DateTimeOffset.TryParse(sunsetText, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var sunset))
    {
        throw new InvalidOperationException("Api:Sunset must be an ISO 8601 timestamp.");
    }

    var deprecation = $"@{sunset.ToUnixTimeSeconds()}";
    var sunsetHeader = sunset.ToString("R", CultureInfo.InvariantCulture);
    app.Use(async (context, next) =>
    {
        if (context.Request.Path.StartsWithSegments("/v1"))
        {
            context.Response.Headers["Deprecation"] = deprecation;
            context.Response.Headers["Sunset"] = sunsetHeader;
        }
        await next();
    });
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

// shortcut: the app migrates itself while one instance runs; a second instance waits on
// the lock instead of racing it, and the flag turns this off once two versions coexist
if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
{
    using var scope = app.Services.CreateScope();
    var database = scope.ServiceProvider.GetRequiredService<ClinicDbContext>().Database;

    await database.OpenConnectionAsync();
    try
    {
        await database.ExecuteSqlRawAsync("SELECT pg_advisory_lock(hashtext('clinic_schema'))");
        await database.MigrateAsync();
    }
    finally
    {
        // closing hands the connection back to the pool, which keeps the session lock, so release it first
        await database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(hashtext('clinic_schema'))");
        await database.CloseConnectionAsync();
    }
}

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapClinicApi();

app.Run();

public partial class Program { }
