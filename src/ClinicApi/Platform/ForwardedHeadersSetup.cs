using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;

namespace ClinicApi.Platform;

/// <summary>Trusts forwarded headers only from the proxies named in configuration.</summary>
public static class ForwardedHeadersSetup
{
    public const string SectionName = "ForwardedHeaders";

    // returns null when no proxy is named: the framework middleware trusts every peer if
    // both trust lists are empty, so the middleware must not be installed at all
    public static ForwardedHeadersOptions? Read(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        var proxies = (section.GetSection("KnownProxies").Get<string[]>() ?? [])
            .Select(text => IPAddress.TryParse(text, out var address)
                ? address
                : throw new InvalidOperationException(
                    $"ForwardedHeaders:KnownProxies entry '{text}' is not an IP address."))
            .ToList();
        var networks = (section.GetSection("KnownNetworks").Get<string[]>() ?? [])
            .Select(text => System.Net.IPNetwork.TryParse(text, out var network)
                ? network
                : throw new InvalidOperationException(
                    $"ForwardedHeaders:KnownNetworks entry '{text}' is not a CIDR network."))
            .ToList();
        if (proxies.Count == 0 && networks.Count == 0)
            return null;

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = section.GetValue("ForwardLimit", 1),
        };
        // the framework default trusts loopback; trust only what this deployment names
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var proxy in proxies)
            options.KnownProxies.Add(proxy);
        foreach (var network in networks)
            options.KnownIPNetworks.Add(network);
        return options;
    }

    public static void Use(IApplicationBuilder app, IConfiguration configuration)
    {
        if (Read(configuration) is { } options)
            app.UseForwardedHeaders(options);
    }
}
