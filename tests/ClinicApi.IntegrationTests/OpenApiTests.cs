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
        Assert.True(paths.TryGetProperty("/v1/bookings/{id}", out var bookingById));
        var bookingPatch = bookingById.GetProperty("patch");
        Assert.True(bookingPatch.GetProperty("responses").TryGetProperty("412", out _));
        Assert.Contains(
            bookingPatch.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "If-Match");

        var bookingPost = bookings.GetProperty("post");
        var responses = bookingPost.GetProperty("responses");
        Assert.True(responses.TryGetProperty("201", out _));
        Assert.True(responses.TryGetProperty("409", out _));
        Assert.True(responses.TryGetProperty("429", out _));
        Assert.True(bookingPost.TryGetProperty("security", out _));
        Assert.Contains(
            bookingPost.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "Idempotency-Key");

        var components = document.GetProperty("components");
        var bearer = components.GetProperty("securitySchemes").GetProperty("Bearer");
        Assert.Equal("bearer", bearer.GetProperty("scheme").GetString());

        var schemas = components.GetProperty("schemas");
        Assert.True(schemas.TryGetProperty("BookingRequest", out var request));
        Assert.True(request.GetProperty("properties").TryGetProperty("slotId", out _));
    }
}
