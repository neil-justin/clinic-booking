using System.Net;
using ClinicApi.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ClinicApi.Tests;

public class ForwardedHeadersTests
{
    [Fact]
    public void Options_TrustOnlyConfiguredProxiesAndNetworks()
    {
        var options = ForwardedHeadersSetup.Read(Config(new Dictionary<string, string?>
        {
            ["ForwardedHeaders:KnownProxies:0"] = "10.0.0.100",
            ["ForwardedHeaders:KnownNetworks:0"] = "10.20.0.0/16",
        }));

        Assert.NotNull(options);
        Assert.Equal(ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, options.ForwardedHeaders);
        Assert.Equal(1, options.ForwardLimit);
        Assert.Equal(IPAddress.Parse("10.0.0.100"), Assert.Single(options.KnownProxies));
        Assert.Equal("10.20.0.0/16", Assert.Single(options.KnownIPNetworks).ToString());
    }

    [Fact]
    public void Options_TrustNoProxyWhenNoneConfigured()
    {
        Assert.Null(ForwardedHeadersSetup.Read(Config([])));
    }

    [Theory]
    [InlineData("ForwardedHeaders:KnownProxies:0", "not-an-ip")]
    [InlineData("ForwardedHeaders:KnownNetworks:0", "10.20.0.0")]
    public void Options_RejectInvalidEntries(string key, string value)
    {
        var config = Config(new Dictionary<string, string?> { [key] = value });

        Assert.Throws<InvalidOperationException>(() => ForwardedHeadersSetup.Read(config));
    }

    [Fact]
    public async Task Middleware_UsesForwardedHeadersFromTrustedProxy()
    {
        var context = Context("10.20.1.5", "198.51.100.7", "https");

        await Pipeline(new Dictionary<string, string?>
        {
            ["ForwardedHeaders:KnownNetworks:0"] = "10.20.0.0/16",
        })(context);

        Assert.Equal(IPAddress.Parse("198.51.100.7"), context.Connection.RemoteIpAddress);
        Assert.Equal("https", context.Request.Scheme);
    }

    [Fact]
    public async Task Middleware_IgnoresForwardedHeadersFromUntrustedPeer()
    {
        var context = Context("203.0.113.10", "198.51.100.7", "https");

        await Pipeline(new Dictionary<string, string?>
        {
            ["ForwardedHeaders:KnownNetworks:0"] = "10.20.0.0/16",
        })(context);

        Assert.Equal(IPAddress.Parse("203.0.113.10"), context.Connection.RemoteIpAddress);
        Assert.Equal("http", context.Request.Scheme);
    }

    [Fact]
    public async Task Middleware_IsNotInstalledWhenNoProxyConfigured()
    {
        var context = Context("127.0.0.1", "198.51.100.7", "https");

        await Pipeline([])(context);

        Assert.Equal(IPAddress.Loopback, context.Connection.RemoteIpAddress);
        Assert.Equal("http", context.Request.Scheme);
    }

    [Fact]
    public async Task Middleware_PicksTheRightmostAddressFromASpoofedChain()
    {
        var context = Context("10.20.1.5", "198.51.100.99, 203.0.113.7", "https");

        await Pipeline(new Dictionary<string, string?>
        {
            ["ForwardedHeaders:KnownNetworks:0"] = "10.20.0.0/16",
        })(context);

        Assert.Equal(IPAddress.Parse("203.0.113.7"), context.Connection.RemoteIpAddress);
    }

    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static RequestDelegate Pipeline(Dictionary<string, string?> values)
    {
        var app = new ApplicationBuilder(new ServiceCollection().AddLogging().BuildServiceProvider());
        ForwardedHeadersSetup.Use(app, Config(values));
        app.Run(_ => Task.CompletedTask);
        return app.Build();
    }

    private static DefaultHttpContext Context(string remoteIp, string forwardedFor, string forwardedProto)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "http";
        context.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
        context.Request.Headers[ForwardedHeadersDefaults.XForwardedForHeaderName] = forwardedFor;
        context.Request.Headers[ForwardedHeadersDefaults.XForwardedProtoHeaderName] = forwardedProto;
        return context;
    }
}
