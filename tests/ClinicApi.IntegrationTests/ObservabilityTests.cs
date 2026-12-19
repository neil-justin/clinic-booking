using System.Diagnostics.Metrics;
using System.Net.Http.Json;
using ClinicApi;
using ClinicApi.Data;
using ClinicApi.Platform;
using ClinicApi.Domain;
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
}
