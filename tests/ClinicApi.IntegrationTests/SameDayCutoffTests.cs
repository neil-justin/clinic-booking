using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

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
