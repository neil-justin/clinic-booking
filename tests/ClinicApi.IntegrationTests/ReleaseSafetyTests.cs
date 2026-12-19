using System.Net;

namespace ClinicApi.IntegrationTests;

public class ReleaseSafetyTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public ReleaseSafetyTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task V1_AdvertisesDeprecationWhenSunsetConfigured()
    {
        var client = _factory.CreateClient("Testing", new Dictionary<string, string?>
        {
            ["Api:Sunset"] = "2027-01-01T00:00:00Z",
        }).AsStaff();

        var response = await client.GetAsync($"/v1/bookings/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("@1798761600", response.Headers.GetValues("Deprecation").Single());
        Assert.Equal("Fri, 01 Jan 2027 00:00:00 GMT", response.Headers.GetValues("Sunset").Single());
    }

    [Fact]
    public async Task V1_OmitsDeprecationWhenNoSunsetConfigured()
    {
        var client = _factory.CreateStaffClient();

        var response = await client.GetAsync($"/v1/bookings/{Guid.NewGuid()}");

        Assert.False(response.Headers.Contains("Deprecation"));
        Assert.False(response.Headers.Contains("Sunset"));
    }

    [Fact]
    public async Task Health_IsNeverDeprecated()
    {
        var client = _factory.CreateClient("Testing", new Dictionary<string, string?>
        {
            ["Api:Sunset"] = "2027-01-01T00:00:00Z",
        });

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Sunset"));
    }
}
