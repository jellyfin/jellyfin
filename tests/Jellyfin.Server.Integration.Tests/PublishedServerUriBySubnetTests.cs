using System.Net;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests;

public sealed class PublishedServerUriBySubnetTests : IClassFixture<JellyfinApplicationFactory>
{
    private const string ClientAddress = "192.168.0.100";

    private readonly JellyfinApplicationFactory _factory;

    public PublishedServerUriBySubnetTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("all=jf.example.com:8443", "http://jf.example.com:8443")]
    [InlineData("all=203.0.113.5:9000", "http://203.0.113.5:9000")]
    [InlineData("all=[fd00::5]:8443", "http://[fd00::5]:8443")]
    [InlineData("all=jf.example.com", "http://jf.example.com:8096")]
    [InlineData("all=https://jf.example.com:8443", "https://jf.example.com:8443")]
    public void GetSmartApiUrl_PublishedServerUriBySubnet_KeepsConfiguredPort(string publishedServerUri, string expected)
    {
        var appHost = _factory.Services.GetRequiredService<IServerApplicationHost>();
        var configurationManager = _factory.Services.GetRequiredService<IServerConfigurationManager>();
        var networkConfiguration = configurationManager.GetNetworkConfiguration();
        networkConfiguration.PublishedServerUriBySubnet = [publishedServerUri];
        configurationManager.SaveConfiguration(NetworkConfigurationStore.StoreKey, networkConfiguration);

        Assert.Equal(expected, appHost.GetSmartApiUrl(IPAddress.Parse(ClientAddress)));
        Assert.Equal(expected, appHost.GetSmartApiUrl(ClientAddress));
    }
}
