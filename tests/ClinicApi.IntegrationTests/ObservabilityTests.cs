using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi;
using ClinicApi.Data;
using ClinicApi.Platform;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class ObservabilityTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public ObservabilityTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Response_WithoutCorrelationId_GetsOne()
    {
        var response = await _factory.CreateClient().GetAsync("/health");

        var id = response.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single();
        Assert.True(Guid.TryParseExact(id, "N", out _));
    }

    [Fact]
    public async Task Response_WithValidCorrelationId_EchoesIt()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add(CorrelationIdMiddleware.HeaderName, "test-correlation-123");

        var response = await _factory.CreateClient().SendAsync(request);

        Assert.Equal("test-correlation-123",
            response.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single());
    }

    [Fact]
    public async Task Response_WithUnsafeCorrelationId_GetsNewId()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.TryAddWithoutValidation(CorrelationIdMiddleware.HeaderName, "bad id");

        var response = await _factory.CreateClient().SendAsync(request);

        var id = response.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single();
        Assert.NotEqual("bad id", id);
        Assert.True(Guid.TryParseExact(id, "N", out _));
    }

    [Fact]
    public async Task SuccessfulBooking_IncrementsBookingsCreated()
    {
        long measurements = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == ClinicMetrics.MeterName && instrument.Name == "clinic.bookings.created")
                meterListener.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, measurement, _, _) =>
            Interlocked.Add(ref measurements, measurement));
        listener.Start();

        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var doctorId = ClinicId.New();
        var patientId = ClinicId.New();
        var slotId = ClinicId.New();
        db.Doctors.Add(new Doctor(doctorId, "Dr Telemetry"));
        db.Patients.Add(new Patient(patientId, "Telemetry Patient", $"{patientId:N}@example.test"));
        db.Slots.Add(new Slot(slotId, doctorId, DateTime.UtcNow.AddDays(30), false));
        await db.SaveChangesAsync();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/bookings")
        {
            Content = JsonContent.Create(new { slotId, patientId }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        request.WithPatient(patientId);
        var response = await _factory.CreateClient().SendAsync(request);
        response.EnsureSuccessStatusCode();

        Assert.True(Interlocked.Read(ref measurements) >= 1);
    }

    [Fact]
    public async Task Health_Ready_ReportsEachDependencyAndPools()
    {
        var client = _factory.CreateClient();

        var live = await client.GetAsync("/health/live");
        var ready = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        var readyContent = await ready.Content.ReadAsStringAsync();
        Assert.True(ready.StatusCode == HttpStatusCode.OK, readyContent);
        using var body = JsonDocument.Parse(readyContent);
        Assert.Equal("ready", body.RootElement.GetProperty("status").GetString());
        var database = body.RootElement.GetProperty("dependencies").GetProperty("database");
        Assert.Equal("healthy", database.GetProperty("status").GetString());
        Assert.True(database.GetProperty("required").GetBoolean());
        Assert.Equal("closed", database.GetProperty("breaker").GetString());
        Assert.True(database.GetProperty("pools").TryGetProperty("writer", out _));
        Assert.True(database.GetProperty("pools").TryGetProperty("reader", out _));
        var redis = body.RootElement.GetProperty("dependencies").GetProperty("redis");
        Assert.Equal("healthy", redis.GetProperty("status").GetString());
        Assert.False(redis.GetProperty("required").GetBoolean());
    }

    [Fact]
    public async Task Health_DatabasePoolSaturation_DegradesThenRecovers()
    {
        using var host = _factory.CreateHost("Testing", new Dictionary<string, string?>
        {
            ["Resilience:DatabasePoolMaxSize"] = "2",
            ["Resilience:DatabasePoolSaturationRatio"] = "0.8",
        });
        using var client = host.CreateClient();
        var connections = new List<(IServiceScope Scope, ClinicDbContext Db)>();
        try
        {
            for (var i = 0; i < 2; i++)
            {
                var scope = host.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
                connections.Add((scope, db));
                await db.Database.OpenConnectionAsync();
            }

            var saturated = await client.GetAsync("/health/ready");

            Assert.Equal(HttpStatusCode.ServiceUnavailable, saturated.StatusCode);
            using (var body = JsonDocument.Parse(await saturated.Content.ReadAsStringAsync()))
            {
                Assert.Equal("not_ready", body.RootElement.GetProperty("status").GetString());
                var database = body.RootElement.GetProperty("dependencies").GetProperty("database");
                Assert.Equal("degraded", database.GetProperty("status").GetString());
                Assert.Equal("connection pool saturated", database.GetProperty("detail").GetString());
                Assert.Equal("closed", database.GetProperty("breaker").GetString());
                var writer = database.GetProperty("pools").GetProperty("writer");
                Assert.Equal(2, writer.GetProperty("busy").GetInt32());
                Assert.Equal(2, writer.GetProperty("max").GetInt32());
                Assert.True(writer.GetProperty("saturated").GetBoolean());
            }
        }
        finally
        {
            foreach (var (scope, db) in connections)
            {
                await db.Database.CloseConnectionAsync();
                scope.Dispose();
            }
        }

        var recovered = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        using var recoveredBody = JsonDocument.Parse(await recovered.Content.ReadAsStringAsync());
        Assert.Equal("ready", recoveredBody.RootElement.GetProperty("status").GetString());
        Assert.Equal(
            "healthy",
            recoveredBody.RootElement.GetProperty("dependencies").GetProperty("database")
                .GetProperty("status").GetString());
    }

    [Fact]
    public async Task Health_DatabaseOutage_StaysLiveThenRecovers()
    {
        using var host = _factory.CreateHost("Testing", new Dictionary<string, string?>
        {
            ["Health:BreakerFailureThreshold"] = "1",
            ["Health:BreakerBreakMs"] = "250",
            ["Health:ProbeTimeoutMs"] = "1000",
        });
        using var client = host.CreateClient();
        (await client.GetAsync("/health/ready")).EnsureSuccessStatusCode();
        var paused = false;
        try
        {
            await _factory.PauseDatabaseAsync();
            paused = true;

            var live = await client.GetAsync("/health/live");
            var failed = await client.GetAsync("/health/ready");
            var skipped = await client.GetAsync("/health/ready");

            Assert.Equal(HttpStatusCode.OK, live.StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
            using (var body = JsonDocument.Parse(await failed.Content.ReadAsStringAsync()))
            {
                Assert.Equal("not_ready", body.RootElement.GetProperty("status").GetString());
                var database = body.RootElement.GetProperty("dependencies").GetProperty("database");
                Assert.Equal("unhealthy", database.GetProperty("status").GetString());
                Assert.Equal("open", database.GetProperty("breaker").GetString());
            }
            using (var body = JsonDocument.Parse(await skipped.Content.ReadAsStringAsync()))
            {
                var database = body.RootElement.GetProperty("dependencies").GetProperty("database");
                Assert.Equal("probe skipped while breaker is open", database.GetProperty("detail").GetString());
            }

            await _factory.UnpauseDatabaseAsync();
            paused = false;
            var recovered = false;
            for (var attempt = 0; attempt < 30 && !recovered; attempt++)
            {
                await Task.Delay(150);
                var response = await client.GetAsync("/health/ready");
                if (response.StatusCode != HttpStatusCode.OK)
                    continue;
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var database = body.RootElement.GetProperty("dependencies").GetProperty("database");
                recovered = database.GetProperty("status").GetString() == "healthy"
                    && database.GetProperty("breaker").GetString() == "closed";
            }

            Assert.True(recovered);
        }
        finally
        {
            if (paused)
                await _factory.UnpauseDatabaseAsync();
        }
    }
}
