using System.IO.Compression;
using Microsoft.AspNetCore.ResponseCompression;

namespace ClinicApi.Platform;

/// <summary>Compresses only public, cacheable GET/HEAD responses; authenticated JSON stays uncompressed.</summary>
public static class ResponseCompressionSetup
{
    public static IServiceCollection AddClinicResponseCompression(this IServiceCollection services)
    {
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["application/problem+json"]);
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
        });
        services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
        services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
        return services;
    }

    public static IApplicationBuilder UseClinicResponseCompression(this IApplicationBuilder app) =>
        app.UseWhen(
            context => IsCompressible(context.Request),
            branch => branch.UseResponseCompression());

    private static bool IsCompressible(HttpRequest request) =>
        (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) &&
        (request.Path.StartsWithSegments("/v1/slots") ||
         request.Path.StartsWithSegments("/openapi") ||
         request.Path.StartsWithSegments("/scalar") ||
         request.Path.StartsWithSegments("/health"));
}
