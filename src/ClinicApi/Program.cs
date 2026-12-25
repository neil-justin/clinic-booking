using System.Globalization;
using System.Threading.RateLimiting;
using ClinicApi;
using ClinicApi.Api;
using ClinicApi.Assistant;
using ClinicApi.Bookings;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Platform;
using ClinicApi.Security;
using ClinicApi.Waitlist;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pgvector.EntityFrameworkCore;
using Scalar.AspNetCore;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);
builder.Services.AddProblemDetails();
builder.Services.AddClinicOpenApi();
builder.Services.AddSingleton<FeatureFlags>();
builder.Services.AddSingleton<DatabasePoolMonitor>();
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton(services => ClinicTime.FromConfiguration(
    services.GetRequiredService<TimeProvider>(),
    services.GetRequiredService<IConfiguration>()));
builder.Services.AddClinicAuth(builder.Configuration);
builder.Services.AddClinicResilience(builder.Configuration);
builder.Services.AddClinicResponseCompression();
builder.Services.AddGroqAssistant(builder.Configuration);
builder.AddClinicObservability();
builder.Services.AddSingleton<INotificationSender, LogNotificationSender>();
builder.Services.AddScoped<BookingAbuseGuard>();
builder.Services.AddScoped<WaitlistOutbox>();
builder.Services.AddHostedService<WaitlistOutboxWorker>();
builder.Services.AddScoped<RetentionPurge>();
builder.Services.AddHostedService<RetentionPurgeWorker>();
builder.Services.AddScoped<BookingArchive>();
builder.Services.AddHostedService<BookingArchiveWorker>();
builder.Services.AddSingleton<SlotSearchCache>(services =>
{
    var configuration = services.GetRequiredService<IConfiguration>();
    var redisConnection = configuration.GetConnectionString("Redis");
    IConnectionMultiplexer? redis = null;
    if (string.IsNullOrWhiteSpace(redisConnection))
    {
        services.GetRequiredService<ILoggerFactory>()
            .CreateLogger("ClinicApi")
            .LogWarning("ConnectionStrings:Redis is not configured; slot search cache is bypassed.");
    }
    else
    {
        // keep starting when Redis is down so reads can fall back to Postgres
        redis = ConnectionMultiplexer.Connect(RedisConnection.Parse(redisConnection));
    }

    return new SlotSearchCache(
        redis,
        services.GetRequiredService<IServiceScopeFactory>(),
        configuration,
        services.GetRequiredService<ClinicTime>(),
        services.GetRequiredService<ILogger<SlotSearchCache>>());
});
builder.Services.AddSingleton<DependencyReadiness>();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("assistant", httpContext =>
    {
        var configuration = httpContext.RequestServices.GetRequiredService<IConfiguration>();
        return RateLimitPartition.GetFixedWindowLimiter(
            AssistantCaller.Key(httpContext.Request),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = configuration.GetValue("Assistant:RateLimit:PermitLimit", 10),
                Window = TimeSpan.FromSeconds(configuration.GetValue("Assistant:RateLimit:WindowSeconds", 60)),
                QueueLimit = 0,
            });
    });
    options.OnRejected = async (context, ct) =>
    {
        var windowSeconds = context.HttpContext.RequestServices
            .GetRequiredService<IConfiguration>()
            .GetValue("Assistant:RateLimit:WindowSeconds", 60);
        var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var value)
            ? (int)Math.Ceiling(value.TotalSeconds)
            : windowSeconds;
        context.HttpContext.Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
        await Results.Problem(
            statusCode: StatusCodes.Status429TooManyRequests,
            title: "assistant rate limited",
            detail: "Too many assistant requests. Retry later.",
            extensions: new Dictionary<string, object?> { ["code"] = "assistant_rate_limited" })
            .ExecuteAsync(context.HttpContext);
    };
});

// Render kills 30s after SIGTERM; finish in-flight requests with headroom before that
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(20));

// read through DI so hosts and tests that supply the connection string after Program starts still land
builder.Services.AddDbContext<ClinicDbContext>((services, options) =>
    ConfigureClinicDatabase(services, options, "Clinic", DatabasePoolMonitor.Writer));

// slot search uses a login that the database itself forbids to write; a missing read-only
// string falls back to the writer with a warning instead of taking the service down
builder.Services.AddDbContext<ClinicReadDbContext>((services, options) =>
    ConfigureClinicDatabase(services, options, "ClinicReadOnly", DatabasePoolMonitor.Reader));

var app = builder.Build();
var clinicTime = app.Services.GetRequiredService<ClinicTime>();
_ = app.Services.GetRequiredService<AuthTokenIssuer>();

ForwardedHeadersSetup.Use(app, builder.Configuration);
app.UseClinicResponseCompression();
app.UseClinicObservability();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    StatusCodeSelector = exception => IsTimeout(exception)
        ? StatusCodes.Status504GatewayTimeout
        : StatusCodes.Status500InternalServerError,
});
app.UseStatusCodePages();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseRequestTimeouts();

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
    // waiting on the advisory lock can outlast the 2s request query timeout
    database.SetCommandTimeout(TimeSpan.FromMinutes(5));

    await database.OpenConnectionAsync();
    try
    {
        await database.ExecuteSqlRawAsync("SELECT pg_advisory_lock(hashtext('clinic_schema'))");
        await database.MigrateAsync();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        await ClinicKnowledgeSeeder.SeedAsync(db);
        await BookingPartitions.EnsureRangeAsync(
            db, clinicTime.UtcNow, BookingPartitions.DefaultMonthsAhead);
    }
    finally
    {
        // closing hands the connection back to the pool, which keeps the session lock, so release it first
        await database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(hashtext('clinic_schema'))");
        await database.CloseConnectionAsync();
    }
}

var version = Environment.GetEnvironmentVariable("APP_VERSION") ?? "dev";
app.MapHealthEndpoints(version);
app.MapClinicApi();

app.Run();

static void ConfigureClinicDatabase(
    IServiceProvider services, DbContextOptionsBuilder options, string name, string pool)
{
    var configuration = services.GetRequiredService<IConfiguration>();
    var configured = configuration.GetConnectionString(name);
    if (string.IsNullOrWhiteSpace(configured))
    {
        services.GetRequiredService<ILoggerFactory>()
            .CreateLogger("ClinicApi")
            .LogWarning("ConnectionStrings:{Name} is not configured; using the writer login.", name);
        configured = configuration.GetConnectionString("Clinic");
    }

    var connectionString = new NpgsqlConnectionStringBuilder(ClinicConnectionString.Normalize(
        configured ?? throw new InvalidOperationException("ConnectionStrings:Clinic is not configured.")))
    {
        Timeout = configuration.GetValue("Resilience:DatabaseTimeoutSeconds", 2),
        CommandTimeout = configuration.GetValue("Resilience:DatabaseTimeoutSeconds", 2),
        MaxPoolSize = Math.Max(1, configuration.GetValue("Resilience:DatabasePoolMaxSize", 20)),
    };
    options.UseNpgsql(connectionString.ConnectionString, npgsql => npgsql.UseVector());
    options.AddInterceptors(new DatabasePoolLeaseInterceptor(
        services.GetRequiredService<DatabasePoolMonitor>(), pool));
}

static bool IsTimeout(Exception exception)
{
    for (Exception? current = exception; current is not null; current = current.InnerException)
    {
        if (current is TimeoutException or OperationCanceledException ||
            current is PostgresException { SqlState: "57014" })
            return true;
    }
    return false;
}

public partial class Program { }
