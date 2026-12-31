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
using MediaBrowser.Controller.Security;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Session;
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

    [Theory]
    [InlineData("PremiereDate", "", true)]
    [InlineData("PremiereDate", "&sortBy=Default", true)]
    [InlineData("SortName", "", false)]
    [InlineData("PremiereDate", "&sortBy=SortName", false)]
    public async Task GetItems_CollectionPlayback_UsesDisplayOrderUnlessOverridden(string displayOrder, string sortParameter, bool oldestFirst)
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));
        var (collection, ironMan, antMan) = CreateCollection(displayOrder);

        var result = await client.GetFromJsonAsync<QueryResult<BaseItemDto>>(
            $"Items?parentId={collection.Id}&recursive=true&filters=IsNotFolder&mediaTypes=Audio,Video&excludeLocationTypes=Virtual&collapseBoxSetItems=false{sortParameter}",
            _jsonOptions,
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Guid[] expected = oldestFirst ? [ironMan.Id, antMan.Id] : [antMan.Id, ironMan.Id];
        Assert.Equal(expected, result.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task GetItems_ApiKeyWithUserDependentCollectionOrder_UsesSortName()
    {
        using var client = _factory.CreateClient();
        _accessToken ??= await AuthHelper.CompleteStartupAsync(client);
        var authenticationManager = _factory.Services.GetRequiredService<IAuthenticationManager>();
        var apiKey = await authenticationManager.CreateApiKey("Collection order test");
        client.DefaultRequestHeaders.AddAuthHeader(apiKey.AccessToken);
        var (collection, ironMan, antMan) = CreateCollection("PlayCount");

        var result = await client.GetFromJsonAsync<QueryResult<BaseItemDto>>(
            $"Items?parentId={collection.Id}&recursive=true&filters=IsNotFolder",
            _jsonOptions,
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal([antMan.Id, ironMan.Id], result.Items.Select(item => item.Id));
    }

    [Theory]
    [InlineData("PremiereDate", true)]
    [InlineData("SortName", false)]
    public async Task SendPlayCommand_CollectionPlayback_UsesDisplayOrder(string displayOrder, bool oldestFirst)
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));
        var (collection, ironMan, antMan) = CreateCollection(displayOrder);
        var userDto = await AuthHelper.GetUserDtoAsync(client);
        var user = _factory.Services.GetRequiredService<IUserManager>().GetUserById(userDto.Id);
        var sessionManager = _factory.Services.GetRequiredService<ISessionManager>();
        var session = await sessionManager.LogSessionActivity("Test Player", "1.0", "test-player", "Test Player", "127.0.0.1", user);
        var command = new PlayRequest { ItemIds = [collection.Id], PlayCommand = PlayCommand.PlayNow };

        await sessionManager.SendPlayCommand(null, session.Id, command, TestContext.Current.CancellationToken);

        Guid[] expected = oldestFirst ? [ironMan.Id, antMan.Id] : [antMan.Id, ironMan.Id];
        Assert.Equal(expected, command.ItemIds);
    }

    private (BoxSet Collection, Movie IronMan, Movie AntMan) CreateCollection(string displayOrder)
    {
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var paths = _factory.Services.GetRequiredService<IServerApplicationPaths>();
        var filmPath = Path.Combine(paths.DataPath, Guid.NewGuid().ToString("N"));
        var parent = new Folder { Id = Guid.NewGuid(), Name = "Movies", Path = filmPath };
        libraryManager.RootFolder.AddChild(parent);
        var library = new CollectionFolder
        {
            Id = Guid.NewGuid(),
            Name = "Movie Library",
            Path = Path.Combine(paths.DefaultUserViewsPath, parent.Id.ToString("N")),
            PhysicalFolderIds = [parent.Id],
            PhysicalLocationsList = [filmPath]
        };
        var userRoot = libraryManager.GetUserRootFolder();
        userRoot.AddChild(library);
        // Reload the root's cached child IDs after adding the library directly.
        userRoot.BeforeMetadataRefresh(false);

        var ironMan = new Movie
        {
            Id = Guid.NewGuid(),
            Name = "Iron Man",
            PremiereDate = new DateTime(2008, 5, 2, 0, 0, 0, DateTimeKind.Utc),
            Path = Path.Combine(filmPath, "Iron Man.mp4")
        };
        var antMan = new Movie
        {
            Id = Guid.NewGuid(),
            Name = "Ant-Man",
            PremiereDate = new DateTime(2015, 7, 17, 0, 0, 0, DateTimeKind.Utc),
            Path = Path.Combine(filmPath, "Ant-Man.mp4")
        };
        var collection = new BoxSet
        {
            Id = Guid.NewGuid(),
            Name = "Collection playback test",
            DisplayOrder = displayOrder,
            LinkedChildren = [LinkedChild.Create(antMan), LinkedChild.Create(ironMan)],
            LibraryFolderIds = [library.Id]
        };

        ironMan.SetParent(parent);
        antMan.SetParent(parent);
        // Grouping by presentation key must keep the two films distinct.
        ironMan.PresentationUniqueKey = ironMan.Id.ToString("N");
        antMan.PresentationUniqueKey = antMan.Id.ToString("N");
        var cancellationToken = TestContext.Current.CancellationToken;
        libraryManager.CreateItems([antMan, ironMan], parent, cancellationToken);
        libraryManager.CreateItems([collection], null, cancellationToken);
        return (collection, ironMan, antMan);
    }
}
