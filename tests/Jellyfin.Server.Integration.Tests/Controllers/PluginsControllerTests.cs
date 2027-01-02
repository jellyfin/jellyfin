using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Mime;
using System.Text;
using System.Threading.Tasks;
using Jellyfin.Extensions.Json;
using MediaBrowser.Model.Plugins;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Controllers;

public sealed class PluginsControllerTests : IClassFixture<JellyfinApplicationFactory>
{
    private readonly JellyfinApplicationFactory _factory;
    private static string? _accessToken;

    public PluginsControllerTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetPlugins_Unauthorized_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/Plugins", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetPlugins_Authorized_ReturnsCorrectResponse()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var response = await client.GetAsync("/Plugins", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(MediaTypeNames.Application.Json, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Encoding.UTF8.BodyName, response.Content.Headers.ContentType?.CharSet);
        _ = await response.Content.ReadFromJsonAsync<PluginInfo[]>(JsonDefaults.Options, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task DisablePlugin_BuiltInPlugin_ReturnsBadRequestAndStaysActive()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var plugin = await GetMusicBrainzPlugin(client);
        Assert.False(plugin.CanUninstall);
        Assert.Equal(PluginStatus.Active, plugin.Status);

        using var response = await client.PostAsync($"/Plugins/{plugin.Id}/{plugin.Version}/Disable", null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(PluginStatus.Active, (await GetMusicBrainzPlugin(client)).Status);
    }

    private static async Task<PluginInfo> GetMusicBrainzPlugin(HttpClient client)
    {
        var plugins = await client.GetFromJsonAsync<PluginInfo[]>("/Plugins", JsonDefaults.Options, TestContext.Current.CancellationToken);
        return Assert.Single(plugins!, p => string.Equals(p.Name, "MusicBrainz", StringComparison.Ordinal));
    }
}
