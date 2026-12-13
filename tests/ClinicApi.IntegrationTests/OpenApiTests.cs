using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ClinicApi.IntegrationTests;

public class OpenApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public OpenApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Document_DescribesEveryV1RouteAndTheBookingContract()
    {
        var client = _factory.CreateClient("Development");

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await response.Content.ReadFromJsonAsync<JsonElement>();
        var paths = document.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/v1/slots", out _));
        Assert.True(paths.TryGetProperty("/v1/bookings", out var bookings));
        Assert.True(paths.TryGetProperty("/v1/bookings/{id}", out _));

        var responses = bookings.GetProperty("post").GetProperty("responses");
        Assert.True(responses.TryGetProperty("201", out _));
        Assert.True(responses.TryGetProperty("409", out _));

        var schemas = document.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.TryGetProperty("BookingRequest", out var request));
        Assert.True(request.GetProperty("properties").TryGetProperty("slotId", out _));
    }
}
