using System;
using MediaBrowser.Controller;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jellyfin.Server.Integration.Tests;

public sealed class PublishedServerUrlTests
{
    private const string PublishedServerUrlVariable = "JELLYFIN_PublishedServerUrl";

    [Theory]
    [InlineData("jellyfin.example.com")]
    [InlineData("192.168.0.5:8096")]
    [InlineData("http://192.168.0.5")]
    [InlineData("http://192.168.0.5:8096")]
    [InlineData("https://jellyfin.example.com")]
    public void LocalApiUrls_PublishedServerUrlSet_UseInternalPort(string publishedServerUrl)
    {
        var previousValue = Environment.GetEnvironmentVariable(PublishedServerUrlVariable);
        Environment.SetEnvironmentVariable(PublishedServerUrlVariable, publishedServerUrl);
        try
        {
            using var factory = new JellyfinApplicationFactory();
            var appHost = factory.Services.GetRequiredService<IServerApplicationHost>();

            // The test server replaces Kestrel, so its configuration only runs when the options are read.
            _ = factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

            Assert.Equal("http://192.168.0.5:8096", appHost.GetLocalApiUrl("192.168.0.5", Uri.UriSchemeHttp));
            Assert.EndsWith(":8096", appHost.GetApiUrlForLocalAccess(), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(PublishedServerUrlVariable, previousValue);
        }
    }
}
