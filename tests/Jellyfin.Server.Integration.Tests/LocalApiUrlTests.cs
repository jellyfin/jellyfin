using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jellyfin.Server.Integration.Tests;

public sealed class LocalApiUrlTests : IClassFixture<JellyfinApplicationFactory>
{
    private readonly JellyfinApplicationFactory _factory;

    public LocalApiUrlTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("localhost", "http", "", "http://localhost:8096")]
    [InlineData("localhost", "http", "jellyfin", "http://localhost:8096/jellyfin")]
    [InlineData("localhost", null, "", "http://localhost:8096")]
    [InlineData("localhost", "https", "", "http://localhost:8096")]
    [InlineData("192.168.0.5", "http", "", "http://192.168.0.5:8096")]
    [InlineData("192.168.0.5", null, "jellyfin", "http://192.168.0.5:8096/jellyfin")]
    [InlineData("[fd00::5]", "http", "", "http://[fd00::5]:8096")]
    [InlineData("https://jellyfin.example.com/", null, "jellyfin", "https://jellyfin.example.com")]
    public void GetLocalApiUrl_AnyHost_UsesHttpAndInternalPort(string hostname, string? scheme, string baseUrl, string expected)
    {
        var appHost = _factory.Services.GetRequiredService<IServerApplicationHost>();
        _factory.Services.GetRequiredService<IServerConfigurationManager>().GetNetworkConfiguration().BaseUrl = baseUrl;

        // The test server replaces Kestrel, so its configuration only runs when the options are read.
        _ = _factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

        Assert.Equal(expected, appHost.GetLocalApiUrl(hostname, scheme));
    }
}
