using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Net.Http.Headers;

namespace ClinicApi.IntegrationTests;

public class EdgeCachingTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public EdgeCachingTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task SlotSearch_BrotliClient_GetsCompressedPublicEdgeCachedResponse()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/slots?date=2027-02-01");
        request.Headers.AcceptEncoding.ParseAdd("br");

        var response = await _factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var encoding = Assert.Single(response.Content.Headers.ContentEncoding);
        Assert.Equal("br", encoding);
        Assert.Contains("Accept-Encoding", response.Headers.GetValues(HeaderNames.Vary));
        Assert.Equal(
            response.Headers.CacheControl!.ToString(),
            response.Headers.GetValues("CDN-Cache-Control").Single());
        Assert.Contains("public", response.Headers.CacheControl!.ToString());
        await using var stream = await response.Content.ReadAsStreamAsync();
        await using var brotli = new BrotliStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(brotli, Encoding.UTF8);
        using var body = JsonDocument.Parse(await reader.ReadToEndAsync());
        Assert.True(body.RootElement.TryGetProperty("total", out _));
    }

    [Fact]
    public async Task SlotSearch_GzipClient_GetsGzipResponse()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/slots?date=2027-02-02");
        request.Headers.AcceptEncoding.ParseAdd("gzip");

        var response = await _factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("gzip", Assert.Single(response.Content.Headers.ContentEncoding));
    }

    [Fact]
    public async Task SlotSearch_WithoutAcceptEncoding_IsNotCompressedButVaries()
    {
        var response = await _factory.CreateClient().GetAsync("/v1/slots?date=2027-02-03");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(response.Content.Headers.ContentEncoding);
        Assert.Contains("Accept-Encoding", response.Headers.GetValues(HeaderNames.Vary));
        Assert.Equal(
            response.Headers.CacheControl!.ToString(),
            response.Headers.GetValues("CDN-Cache-Control").Single());
    }

    [Fact]
    public async Task NotModifiedSlotSearch_KeepsEdgeCacheHeadersWithoutCompression()
    {
        var client = _factory.CreateClient();
        var url = "/v1/slots?date=2027-02-04";
        var first = await client.GetAsync(url);
        first.EnsureSuccessStatusCode();
        var etag = first.Headers.GetValues(HeaderNames.ETag).Single();

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation(HeaderNames.IfNoneMatch, etag);
        request.Headers.AcceptEncoding.ParseAdd("br");
        var notModified = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
        Assert.Empty(notModified.Content.Headers.ContentEncoding);
        Assert.Equal(
            notModified.Headers.CacheControl!.ToString(),
            notModified.Headers.GetValues("CDN-Cache-Control").Single());
        Assert.Equal(etag, notModified.Headers.GetValues(HeaderNames.ETag).Single());
    }

    [Fact]
    public async Task NonPublicV1Response_IsNoStoreAndNotCompressed()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/bookings/{Guid.NewGuid()}");
        request.Headers.AcceptEncoding.ParseAdd("gzip");

        var response = await _factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("no-store", response.Headers.GetValues(HeaderNames.CacheControl).Single());
        Assert.False(response.Headers.Contains("CDN-Cache-Control"));
        Assert.Empty(response.Content.Headers.ContentEncoding);
    }
}
