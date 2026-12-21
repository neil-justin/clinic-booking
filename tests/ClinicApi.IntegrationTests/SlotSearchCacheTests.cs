using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace ClinicApi.IntegrationTests;

public class SlotSearchCacheTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public SlotSearchCacheTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task RepeatedSearch_ReturnsCachedResponseAndNotModified()
    {
        var seeded = await SeedAsync(daysAhead: 100);
        var client = _factory.CreateClient();
        var url = Url(seeded.Date);

        var first = await client.GetAsync(url);
        first.EnsureSuccessStatusCode();
        var etag = first.Headers.GetValues("ETag").Single();
        var body = await first.Content.ReadAsStringAsync();

        var second = await client.GetAsync(url);
        second.EnsureSuccessStatusCode();
        Assert.Equal("MISS", first.Headers.GetValues("X-Cache").Single());
        Assert.Equal("HIT", second.Headers.GetValues("X-Cache").Single());
        Assert.Equal(etag, second.Headers.GetValues("ETag").Single());
        Assert.Equal(body, await second.Content.ReadAsStringAsync());
        Assert.Contains("stale-while-revalidate", second.Headers.CacheControl!.ToString());

        using var conditional = new HttpRequestMessage(HttpMethod.Get, url);
        conditional.Headers.TryAddWithoutValidation("If-None-Match", etag);
        var notModified = await client.SendAsync(conditional);
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
        Assert.Equal(string.Empty, await notModified.Content.ReadAsStringAsync());
        Assert.Equal(etag, notModified.Headers.GetValues("ETag").Single());
    }

    [Fact]
    public async Task Booking_InvalidatesCachedSearchAndReturnsNewerVersion()
    {
        var seeded = await SeedAsync(daysAhead: 101);
        var client = _factory.CreateClient();
        var url = Url(seeded.Date);

        var before = await client.GetAsync(url);
        before.EnsureSuccessStatusCode();
        Assert.Equal(1, await TotalAsync(before));
        var versionBefore = long.Parse(
            before.Headers.GetValues("X-Slot-Version").Single(), CultureInfo.InvariantCulture);

        using var bookingRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/bookings")
        {
            Content = JsonContent.Create(new { slotId = seeded.SlotId, patientId = seeded.PatientId }),
        };
        bookingRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        bookingRequest.WithPatient(seeded.PatientId);
        var booked = await _factory.CreateClient().SendAsync(bookingRequest);
        booked.EnsureSuccessStatusCode();
        var versionAfter = long.Parse(
            booked.Headers.GetValues("X-Slot-Version").Single(), CultureInfo.InvariantCulture);
        Assert.True(versionAfter > versionBefore);

        var after = await client.GetAsync($"{url}&minVersion={versionAfter}");
        after.EnsureSuccessStatusCode();
        Assert.Equal(0, await TotalAsync(after));
        Assert.Equal("MISS", after.Headers.GetValues("X-Cache").Single());

        var cached = await client.GetAsync(url);
        cached.EnsureSuccessStatusCode();
        Assert.Equal("HIT", cached.Headers.GetValues("X-Cache").Single());
        Assert.Equal(0, await TotalAsync(cached));
    }

    [Fact]
    public async Task ColdConcurrentSearches_HitDatabaseOnce()
    {
        var seeded = await SeedAsync(daysAhead: 102);
        var dateText = seeded.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        long loads = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == ClinicMetrics.MeterName &&
                instrument.Name == "clinic.slotsearch.db_loads")
                meterListener.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, measurement, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "slot_date" && tag.Value as string == dateText)
                    Interlocked.Add(ref loads, measurement);
            }
        });
        listener.Start();

        var client = _factory.CreateClient();
        var responses = await Task.WhenAll(
            Enumerable.Range(0, 20).Select(_ => client.GetAsync(Url(seeded.Date))));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(1, Interlocked.Read(ref loads));
    }

    [Fact]
    public async Task StaleSearch_IsServedWhileRefreshingInBackground()
    {
        var seeded = await SeedAsync(daysAhead: 103);
        var client = _factory.CreateClient(
            "Testing",
            new Dictionary<string, string?>
            {
                ["Cache:FreshSeconds"] = "0",
                ["Cache:StaleSeconds"] = "60",
            });
        var url = Url(seeded.Date);

        var first = await client.GetAsync(url);
        first.EnsureSuccessStatusCode();
        Assert.Equal("MISS", first.Headers.GetValues("X-Cache").Single());
        Assert.Equal(1, await TotalAsync(first));

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.Slots.Add(new Slot(
                ClinicId.New(),
                seeded.DoctorId,
                seeded.Date.ToDateTime(new TimeOnly(10, 0), DateTimeKind.Utc),
                false));
            await db.SaveChangesAsync();
        }

        var stale = await client.GetAsync(url);
        stale.EnsureSuccessStatusCode();
        Assert.Equal("STALE", stale.Headers.GetValues("X-Cache").Single());
        Assert.Equal(1, await TotalAsync(stale));

        var refreshed = false;
        for (var attempt = 0; attempt < 40 && !refreshed; attempt++)
        {
            await Task.Delay(50);
            var next = await client.GetAsync(url);
            next.EnsureSuccessStatusCode();
            refreshed = await TotalAsync(next) == 2;
        }

        Assert.True(refreshed);
    }

    [Fact]
    public async Task KeyPrefix_KeepsCacheKeysSeparate()
    {
        var seeded = await SeedAsync(daysAhead: 104);
        var client = _factory.CreateClient(
            "Testing",
            new Dictionary<string, string?> { ["Cache:KeyPrefix"] = "testprefix:" });
        var dateText = seeded.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var response = await client.GetAsync(Url(seeded.Date));
        response.EnsureSuccessStatusCode();

        using var redis = await ConnectionMultiplexer.ConnectAsync(_factory.RedisConnectionString);
        var db = redis.GetDatabase();
        Assert.True(await db.KeyExistsAsync("testprefix:clinic:slots:version"));
        Assert.True(await db.KeyExistsAsync($"testprefix:clinic:slots:search:{dateText}:all:1:20"));
        Assert.False(await db.KeyExistsAsync($"clinic:slots:search:{dateText}:all:1:20"));
    }

    [Fact]
    public async Task InvalidMinVersion_ReturnsProblem()
    {
        var response = await _factory.CreateClient().GetAsync("/v1/slots?date=2027-01-15&minVersion=-1");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_min_version", body.GetProperty("code").GetString());
    }

    private static async Task<int> TotalAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("total").GetInt32();
    }

    private static string Url(DateOnly date) =>
        $"/v1/slots?date={date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

    private async Task<Seeded> SeedAsync(int daysAhead)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(daysAhead));
        var doctorId = ClinicId.New();
        var patientId = ClinicId.New();
        var slotId = ClinicId.New();
        db.Doctors.Add(new Doctor(doctorId, "Dr Cache"));
        db.Patients.Add(new Patient(patientId, "Cache Patient", $"{patientId:N}@example.test"));
        db.Slots.Add(new Slot(
            slotId, doctorId, date.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc), false));
        await db.SaveChangesAsync();
        return new Seeded(doctorId, patientId, slotId, date);
    }

    private sealed record Seeded(Guid DoctorId, Guid PatientId, Guid SlotId, DateOnly Date);
}
