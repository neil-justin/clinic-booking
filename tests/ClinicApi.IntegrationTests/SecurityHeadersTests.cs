using System.Net;
using System.Net.Http.Json;
using ClinicApi.Security;

namespace ClinicApi.IntegrationTests;

public class SecurityHeadersTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public SecurityHeadersTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task HealthResponse_HasBaselineSecurityHeaders()
    {
        var response = await _factory.CreateClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal(SecurityHeadersMiddleware.HstsValue, response.Headers.GetValues("Strict-Transport-Security").Single());
        Assert.Equal(
            SecurityHeadersMiddleware.ApiContentSecurityPolicy,
            response.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task UnauthorizedResponse_StillHasSecurityHeaders()
    {
        var response = await _factory.CreateClient().GetAsync($"/v1/bookings/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(SecurityHeadersMiddleware.HstsValue, response.Headers.GetValues("Strict-Transport-Security").Single());
    }

    [Fact]
    public async Task DevelopmentResponse_OmitsHstsButKeepsNosniff()
    {
        var response = await _factory.CreateClient("Development").GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task CredentialResponse_IsNotCacheable()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync(
            "/v1/auth/token", new { email = "nobody@example.test", password = "wrong" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("no-store", response.Headers.GetValues("Cache-Control").Single());
    }
}
