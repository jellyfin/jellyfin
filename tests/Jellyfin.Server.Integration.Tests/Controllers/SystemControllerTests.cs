using System;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Jellyfin.Extensions.Json;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.System;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Controllers;

public sealed class SystemControllerTests : IClassFixture<JellyfinApplicationFactory>
{
    private readonly JellyfinApplicationFactory _factory;

    public SystemControllerTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("https://jellyfin.example.com")]
    [InlineData("https://jellyfin.example.com:8443")]
    [InlineData("http://jellyfin.example.com")]
    [InlineData("http://jellyfin.example.com:8097")]
    [InlineData("http://jellyfin.example.com:8096")]
    [InlineData("https://localhost")]
    [InlineData("http://localhost:8097")]
    public async Task GetPublicSystemInfo_PublishedServerUriByRequest_ReturnsRequestedAddress(string address)
    {
        var client = _factory.CreateClient();
        _factory.Services.GetRequiredService<IServerConfigurationManager>()
            .GetNetworkConfiguration()
            .EnablePublishedServerUriByRequest = true;

        var info = await client.GetFromJsonAsync<PublicSystemInfo>(
            new Uri(address + "/System/Info/Public"),
            JsonDefaults.Options,
            TestContext.Current.CancellationToken);

        Assert.Equal(address, info?.LocalAddress);
    }
}
