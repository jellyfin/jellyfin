using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api.Models.ApiKeyDtos;
using Jellyfin.Api.Models.PlaylistDtos;
using Jellyfin.Api.Models.UserDtos;
using Jellyfin.Extensions.Json;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Playlists;
using MediaBrowser.Model.Querying;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Controllers;

public sealed class PlaylistsControllerTests : IClassFixture<JellyfinApplicationFactory>
{
    private static readonly SemaphoreSlim _setupLock = new(1, 1);
    private static Accounts? _accounts;

    private readonly JellyfinApplicationFactory _factory;
    private readonly JsonSerializerOptions _jsonOptions = JsonDefaults.Options;

    public PlaylistsControllerTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("Playlists/{0}")]
    [InlineData("Playlists/{0}/Users")]
    [InlineData("Playlists/{0}/Users/{1}")]
    [InlineData("Playlists/{0}/Items")]
    public async Task Get_ApiKey_Ok(string format)
    {
        var accounts = await GetAccounts();
        var playlistId = await CreatePlaylist(accounts, false, new PlaylistUserPermissions(accounts.OtherId, false));

        using var response = await Client(accounts.ApiKey).GetAsync(Url(format, playlistId, accounts.OtherId), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task UpdatePlaylist_ApiKey_SharesPrivatePlaylist()
    {
        var accounts = await GetAccounts();
        var playlistId = await CreatePlaylist(accounts, false);

        using var response = await Client(accounts.ApiKey).PostAsJsonAsync(
            Url("Playlists/{0}", playlistId),
            new UpdatePlaylistDto { Users = [new PlaylistUserPermissions(accounts.OtherId, false)] },
            _jsonOptions,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var share = Assert.Single((await GetPlaylist(accounts, playlistId)).Shares);
        Assert.Equal(accounts.OtherId, share.UserId);
    }

    [Fact]
    public async Task UpdatePlaylistUser_ApiKey_SharesPublicPlaylist()
    {
        var accounts = await GetAccounts();
        var playlistId = await CreatePlaylist(accounts, true);

        using var response = await Share(Client(accounts.ApiKey), playlistId, accounts.OtherId);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var share = Assert.Single((await GetPlaylist(accounts, playlistId)).Shares);
        Assert.Equal(accounts.OtherId, share.UserId);
        Assert.True(share.CanEdit);
    }

    [Fact]
    public async Task RemoveUserFromPlaylist_ApiKey_NoContent()
    {
        var accounts = await GetAccounts();
        var playlistId = await CreatePlaylist(accounts, false, new PlaylistUserPermissions(accounts.OtherId, false));

        using var response = await Client(accounts.ApiKey).DeleteAsync(Url("Playlists/{0}/Users/{1}", playlistId, accounts.OtherId), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task AddAndMoveItem_ApiKey_Reorders()
    {
        var accounts = await GetAccounts();
        var playlistId = await CreatePlaylist(accounts, false);
        var first = CreateSong("first");
        var second = CreateSong("second");
        var client = Client(accounts.ApiKey);

        using var added = await client.PostAsync(Url("Playlists/{0}/Items", playlistId) + $"?ids={first:N},{second:N}", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, added.StatusCode);
        Assert.Equal(new[] { first, second }, (await GetPlaylist(accounts, playlistId)).ItemIds);

        using var moved = await client.PostAsync(Url("Playlists/{0}/Items", playlistId) + $"/{second:N}/Move/0", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, moved.StatusCode);
        Assert.Equal(new[] { second, first }, (await GetPlaylist(accounts, playlistId)).ItemIds);
    }

    [Fact]
    public async Task UpdatePlaylistUser_ApiKeyMissingPlaylist_NotFound()
    {
        var accounts = await GetAccounts();

        using var response = await Share(Client(accounts.ApiKey), Guid.NewGuid(), accounts.OtherId);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.NotFound)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task ShareAndChange_OtherUser_Refused(bool isPublic, HttpStatusCode expected)
    {
        var accounts = await GetAccounts();
        var playlistId = await CreatePlaylist(accounts, isPublic, new PlaylistUserPermissions(accounts.OwnerId, false));
        var client = Client(accounts.OtherToken);
        var cancellationToken = TestContext.Current.CancellationToken;

        using var share = await Share(client, playlistId, accounts.OtherId);
        Assert.Equal(expected, share.StatusCode);

        using var update = await client.PostAsJsonAsync(
            Url("Playlists/{0}", playlistId),
            new UpdatePlaylistDto { Users = [new PlaylistUserPermissions(accounts.OtherId, true)] },
            _jsonOptions,
            cancellationToken);
        Assert.Equal(expected, update.StatusCode);

        using var remove = await client.DeleteAsync(Url("Playlists/{0}/Users/{1}", playlistId, accounts.OwnerId), cancellationToken);
        Assert.Equal(expected, remove.StatusCode);

        using var add = await client.PostAsync(Url("Playlists/{0}/Items", playlistId) + $"?ids={Guid.NewGuid():N}", null, cancellationToken);
        Assert.Equal(expected, add.StatusCode);

        using var move = await client.PostAsync(Url("Playlists/{0}/Items", playlistId) + $"/{Guid.NewGuid():N}/Move/0", null, cancellationToken);
        Assert.Equal(expected, move.StatusCode);

        // Asking to act as the owner is still refused for a non-administrator.
        using var addAsOwner = await client.PostAsync(Url("Playlists/{0}/Items", playlistId) + $"?userId={accounts.OwnerId:N}&ids={Guid.NewGuid():N}", null, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, addAsOwner.StatusCode);

        var remaining = Assert.Single((await GetPlaylist(accounts, playlistId)).Shares);
        Assert.Equal(accounts.OwnerId, remaining.UserId);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.NotFound)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task UpdatePlaylistUser_AdministratorNotOwner_Refused(bool isPublic, HttpStatusCode expected)
    {
        var accounts = await GetAccounts();
        var playlistId = await CreatePlaylist(accounts, isPublic);

        using var response = await Share(Client(accounts.AdminToken), playlistId, accounts.OtherId);

        Assert.Equal(expected, response.StatusCode);
    }

    private static string Url(string format, Guid playlistId, Guid userId = default)
        => string.Format(System.Globalization.CultureInfo.InvariantCulture, format, playlistId.ToString("N"), userId.ToString("N"));

    private HttpClient Client(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(token);
        return client;
    }

    private Task<HttpResponseMessage> Share(HttpClient client, Guid playlistId, Guid userId)
        => client.PostAsJsonAsync(
            Url("Playlists/{0}/Users/{1}", playlistId, userId),
            new UpdatePlaylistUserDto { CanEdit = true },
            _jsonOptions,
            TestContext.Current.CancellationToken);

    private async Task<Guid> CreatePlaylist(Accounts accounts, bool isPublic, params PlaylistUserPermissions[] shares)
    {
        using var response = await Client(accounts.OwnerToken).PostAsJsonAsync(
            "Playlists",
            new CreatePlaylistDto
            {
                Name = Guid.NewGuid().ToString("N"),
                UserId = accounts.OwnerId,
                MediaType = Data.Enums.MediaType.Audio,
                IsPublic = isPublic,
                Users = shares
            },
            _jsonOptions,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<PlaylistCreationResult>(_jsonOptions, TestContext.Current.CancellationToken);
        return Guid.Parse(result!.Id);
    }

    private async Task<PlaylistDto> GetPlaylist(Accounts accounts, Guid playlistId)
    {
        using var response = await Client(accounts.OwnerToken).GetAsync(Url("Playlists/{0}", playlistId), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PlaylistDto>(_jsonOptions, TestContext.Current.CancellationToken))!;
    }

    private Guid CreateSong(string name)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".mp3");
        File.WriteAllBytes(path, []);
        var song = new Audio { Id = Guid.NewGuid(), Name = name, Path = path };
        _factory.Services.GetRequiredService<ILibraryManager>().CreateItem(song, null);
        return song.Id;
    }

    private async Task<Accounts> GetAccounts()
    {
        await _setupLock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (_accounts is not null)
            {
                return _accounts;
            }

            var adminToken = await AuthHelper.CompleteStartupAsync(_factory.CreateClient());
            var admin = Client(adminToken);

            using var created = await admin.PostAsync("Auth/Keys?app=test", null, TestContext.Current.CancellationToken);
            created.EnsureSuccessStatusCode();
            var keys = await admin.GetFromJsonAsync<QueryResult<AuthenticationInfoDto>>("Auth/Keys", _jsonOptions, TestContext.Current.CancellationToken);

            var (ownerId, ownerToken) = await CreateUser(admin, "owner");
            var (otherId, otherToken) = await CreateUser(admin, "other");

            _accounts = new Accounts(adminToken, keys!.Items[0].AccessToken!, ownerId, ownerToken, otherId, otherToken);
            return _accounts;
        }
        finally
        {
            _setupLock.Release();
        }
    }

    private async Task<(Guid Id, string Token)> CreateUser(HttpClient admin, string name)
    {
        using var created = await admin.PostAsJsonAsync("Users/New", new CreateUserByName { Name = name, Password = name }, _jsonOptions, TestContext.Current.CancellationToken);
        created.EnsureSuccessStatusCode();
        var user = await created.Content.ReadFromJsonAsync<UserDto>(_jsonOptions, TestContext.Current.CancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Post, "Users/AuthenticateByName");
        request.Headers.TryAddWithoutValidation(AuthHelper.AuthHeaderName, AuthHelper.DummyAuthHeader.Replace("69420", name, StringComparison.Ordinal));
        request.Content = JsonContent.Create(new AuthenticateUserByName { Username = name, Pw = name }, options: _jsonOptions);
        using var response = await _factory.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        return (user!.Id, body.RootElement.GetProperty("AccessToken").GetString()!);
    }

    private sealed record Accounts(string AdminToken, string ApiKey, Guid OwnerId, string OwnerToken, Guid OtherId, string OtherToken);
}
