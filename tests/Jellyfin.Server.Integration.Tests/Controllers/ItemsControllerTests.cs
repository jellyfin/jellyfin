using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Jellyfin.Extensions.Json;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Controllers;

public sealed class ItemsControllerTests : IClassFixture<JellyfinApplicationFactory>
{
    private readonly JellyfinApplicationFactory _factory;
    private readonly JsonSerializerOptions _jsonOptions = JsonDefaults.Options;
    private static string? _accessToken;

    public ItemsControllerTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetItems_BoxSetFilterWithCollectionsLibrary_ReturnsOnlyItsBoxSets()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var first = await CreateLibraryWithBoxSetAsync("First");
        var second = await CreateLibraryWithBoxSetAsync("Second");

        foreach (var (libraryId, boxSetId) in new[] { first, second })
        {
            var result = await client.GetFromJsonAsync<QueryResult<BaseItemDto>>(
                $"Items?parentId={libraryId}&includeItemTypes=BoxSet&recursive=true",
                _jsonOptions,
                TestContext.Current.CancellationToken);
            Assert.NotNull(result);
            Assert.Equal(boxSetId, Assert.Single(result.Items).Id);
        }
    }

    [Fact]
    public async Task GetItems_NoApiKeyOrUserId_Success()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var response = await client.GetAsync("Items", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("Users/{0}/Items")]
    [InlineData("Users/{0}/Items/Resume")]
    public async Task GetUserItems_NonexistentUserId_NotFound(string format)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var response = await client.GetAsync(string.Format(CultureInfo.InvariantCulture, format, Guid.NewGuid()), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("Items?userId={0}")]
    [InlineData("Users/{0}/Items")]
    [InlineData("Users/{0}/Items/Resume")]
    public async Task GetItems_UserId_Ok(string format)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var userDto = await AuthHelper.GetUserDtoAsync(client);

        var response = await client.GetAsync(string.Format(CultureInfo.InvariantCulture, format, userDto.Id), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = await response.Content.ReadFromJsonAsync<QueryResult<BaseItemDto>>(_jsonOptions, TestContext.Current.CancellationToken);
        Assert.NotNull(items);
    }

    private async Task<(Guid LibraryId, Guid BoxSetId)> CreateLibraryWithBoxSetAsync(string name)
    {
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var dataPath = _factory.Services.GetRequiredService<IServerApplicationPaths>().DataPath;
        var path = Directory.CreateDirectory(Path.Combine(dataPath, name)).FullName;
        var folder = new Folder { Name = name, Path = path };
        libraryManager.RootFolder.AddChild(folder);
        var options = new LibraryOptions { PathInfos = [new MediaPathInfo(path)], EnableRealtimeMonitor = false };
        await libraryManager.AddVirtualFolder(name, CollectionTypeOptions.boxsets, options, false);
        var library = libraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().Single(f => f.Name == name);
        var boxSet = new BoxSet
        {
            Name = name,
            Path = Directory.CreateDirectory(Path.Combine(path, name + " [boxset]")).FullName
        };
        folder.AddChild(boxSet);
        return (library.Id, boxSet.Id);
    }
}
