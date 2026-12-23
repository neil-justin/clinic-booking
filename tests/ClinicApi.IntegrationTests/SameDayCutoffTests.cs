using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ClinicApi.IntegrationTests;

public class SameDayCutoffTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public SameDayCutoffTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Slots_KeepPastSlotWhenTheFlagIsOff()
    {
        var (doctorId, date) = await SeedPastSlotAsync();

        Assert.Equal(1, await TotalAsync(_factory.CreateClient(), date, doctorId));
    }

    [Fact]
    public async Task Slots_HidePastSlotWhenTheFlagIsOn()
    {
        var (doctorId, date) = await SeedPastSlotAsync();
        var client = _factory.CreateClient("Testing", Cutoff(enabled: true, percentage: 100));

        Assert.Equal(0, await TotalAsync(client, date, doctorId));
    }

    [Fact]
    public async Task Slots_KeepPastSlotWhenTheKillSwitchIsOff()
    {
        var (doctorId, date) = await SeedPastSlotAsync();
        var client = _factory.CreateClient("Testing", Cutoff(enabled: false, percentage: 100));

        Assert.Equal(1, await TotalAsync(client, date, doctorId));
    }

    [Fact]
    public async Task Slots_SpringForwardDay_UsesClinicLocalDateBoundaries()
    {
        var seeded = await SeedAsync(
            Utc(2027, 3, 14, 4, 59),
            Utc(2027, 3, 14, 5, 0),
            Utc(2027, 3, 15, 3, 30),
            Utc(2027, 3, 15, 4, 0));

        var body = await SearchAsync(
            _factory.CreateClient("Testing", NewYorkSettings()),
            new DateOnly(2027, 3, 14),
            seeded.DoctorId);

        Assert.Equal(2, body.GetProperty("total").GetInt32());
        Assert.Equal(
            new[] { seeded.SlotIds[1], seeded.SlotIds[2] },
            body.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
    }

    [Fact]
    public async Task Slots_FallBackDay_IncludesTheRepeatedAndLateLocalHours()
    {
        var seeded = await SeedAsync(
            Utc(2027, 11, 7, 3, 59),
            Utc(2027, 11, 7, 4, 0),
            Utc(2027, 11, 7, 6, 30),
            Utc(2027, 11, 8, 4, 30),
            Utc(2027, 11, 8, 5, 0));

        var body = await SearchAsync(
            _factory.CreateClient("Testing", NewYorkSettings()),
            new DateOnly(2027, 11, 7),
            seeded.DoctorId);

        Assert.Equal(3, body.GetProperty("total").GetInt32());
        Assert.Equal(
            new[] { seeded.SlotIds[1], seeded.SlotIds[2], seeded.SlotIds[3] },
            body.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
    }

    [Fact]
    public async Task Slots_SameDayCutoff_UsesInjectedClock()
    {
        var seeded = await SeedAsync(
            Utc(2027, 3, 14, 8, 29),
            Utc(2027, 3, 14, 8, 30),
            Utc(2027, 3, 14, 9, 0));
        var settings = NewYorkSettings();
        settings["Features:SameDayCutoff:Enabled"] = "true";
        settings["Features:SameDayCutoff:Percentage"] = "100";
        settings["Features:SameDayCutoff:Hours"] = "2";
        var clock = new FixedTime(new DateTimeOffset(2027, 3, 14, 6, 30, 0, TimeSpan.Zero));
        var client = _factory.CreateClient("Testing", settings, services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        });

        var body = await SearchAsync(client, new DateOnly(2027, 3, 14), seeded.DoctorId);

        Assert.Equal(2, body.GetProperty("total").GetInt32());
        Assert.Equal(
            new[] { seeded.SlotIds[1], seeded.SlotIds[2] },
            body.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
    }

    private static Dictionary<string, string?> NewYorkSettings() => new()
    {
        ["Clinic:TimeZone"] = "America/New_York",
    };

    private static async Task<JsonElement> SearchAsync(HttpClient client, DateOnly date, Guid doctorId)
    {
        var response = await client.GetAsync(
            $"/v1/slots?date={date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}" +
            $"&doctorId={doctorId}&pageSize=100");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<SeededSlots> SeedAsync(params DateTime[] startsAtUtc)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var doctorId = ClinicId.New();
        var slotIds = startsAtUtc.Select(_ => ClinicId.New()).ToArray();

        db.Doctors.Add(new Doctor(doctorId, "Dr DST"));
        for (var i = 0; i < startsAtUtc.Length; i++)
            db.Slots.Add(new Slot(slotIds[i], doctorId, startsAtUtc[i], false));
        await db.SaveChangesAsync();

        return new SeededSlots(doctorId, slotIds);
    }

    private static DateTime Utc(int year, int month, int day, int hour, int minute = 0) =>
        new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    private sealed record SeededSlots(Guid DoctorId, Guid[] SlotIds);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static Dictionary<string, string?> Cutoff(bool enabled, int percentage) => new()
    {
        ["Features:SameDayCutoff:Enabled"] = enabled.ToString(),
        ["Features:SameDayCutoff:Percentage"] = percentage.ToString(CultureInfo.InvariantCulture),
        ["Features:SameDayCutoff:Hours"] = "0",
    };

    private async Task<(Guid DoctorId, DateOnly Date)> SeedPastSlotAsync()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();

        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));
        var doctorId = ClinicId.New();
        db.Doctors.Add(new Doctor(doctorId, "Dr Cutoff"));
        db.Slots.Add(new Slot(ClinicId.New(), doctorId, date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), false));
        await db.SaveChangesAsync();

        return (doctorId, date);
    }

    private static async Task<int> TotalAsync(HttpClient client, DateOnly date, Guid doctorId)
    {
        var response = await client.GetAsync(
            $"/v1/slots?date={date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}&doctorId={doctorId}");
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("total").GetInt32();
    }
}
