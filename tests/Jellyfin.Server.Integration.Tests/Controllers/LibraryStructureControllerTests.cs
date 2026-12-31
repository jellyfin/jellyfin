using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api.Models.LibraryStructureDto;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions.Json;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.v3.Priority;

namespace Jellyfin.Server.Integration.Tests.Controllers;

[TestCaseOrderer(typeof(PriorityOrderer))]
public sealed class LibraryStructureControllerTests : IClassFixture<JellyfinApplicationFactory>
{
    private readonly JellyfinApplicationFactory _factory;
    private readonly JsonSerializerOptions _jsonOptions = JsonDefaults.Options;
    private static string? _accessToken;

    public LibraryStructureControllerTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    [Priority(-3)]
    public async Task AddVirtualFolder_WithWarmDirectoryServiceCache_InvalidatesTheParentListing()
    {
        const string Name = "stale-cache-test";

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var directoryService = _factory.Services.GetRequiredService<IDirectoryService>();
        var rootFolderPath = _factory.Services.GetRequiredService<IServerApplicationPaths>().DefaultUserViewsPath;

        // Cache a listing of the libraries root taken before the new folder exists. Everything
        // resolving through this DirectoryService keeps reading that listing until it is dropped,
        // so the library stays invisible. Making the caches shared once turned this into a real
        // test failure, see UpdateLibraryOptions_Valid_Success.
        Assert.DoesNotContain(
            directoryService.GetFileSystemEntries(rootFolderPath),
            x => string.Equals(x.Name, Name, StringComparison.Ordinal));

        var body = new AddVirtualFolderDto()
        {
            LibraryOptions = new LibraryOptions()
            {
                Enabled = false
            }
        };

        using var response = await client.PostAsJsonAsync($"Library/VirtualFolders?name={Name}&refreshLibrary=false", body, _jsonOptions, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        Assert.Contains(
            directoryService.GetFileSystemEntries(rootFolderPath),
            x => string.Equals(x.Name, Name, StringComparison.Ordinal));

        using var cleanup = await client.DeleteAsync($"Library/VirtualFolders?name={Name}&refreshLibrary=false", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, cleanup.StatusCode);
    }

    // A user can only give a folder to one library, whichever way they do it.
    [Theory]
    [Priority(-3)]
    [InlineData("Movies", false)]
    [InlineData("Movies/", false)]
    [InlineData("Movies/Kids", false)]
    [InlineData("", false)]
    [InlineData("Movies 2", true)]
    public async Task FolderOfAnotherLibrary_IsRefused(string relativePath, bool isAllowed)
    {
        const string First = "one-library-first";
        const string Second = "one-library-second";
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));
        var media = Path.Combine(_factory.Services.GetRequiredService<IServerApplicationPaths>().ProgramDataPath, "one-library-media");
        foreach (var folder in new[] { "Movies/Kids", "Movies 2" })
        {
            Directory.CreateDirectory(Path.Combine(media, folder));
        }

        var path = relativePath.Length == 0 ? media : Path.Combine(media, relativePath);
        var status = isAllowed ? HttpStatusCode.NoContent : HttpStatusCode.BadRequest;
        await AssertStatusAsync(HttpStatusCode.NoContent, client.PostAsJsonAsync(GetUrl(First, Path.Combine(media, "Movies")), new AddVirtualFolderDto(), _jsonOptions, TestContext.Current.CancellationToken));
        try
        {
            // A new library with the folder.
            await AssertStatusAsync(status, client.PostAsJsonAsync(GetUrl(Second, path), new AddVirtualFolderDto(), _jsonOptions, TestContext.Current.CancellationToken));
            Assert.Equal(isAllowed ? [Second] : [], (await GetLibrariesAsync()).Where(l => l.Name.StartsWith(Second, StringComparison.Ordinal)).Select(l => l.Name));
            if (isAllowed)
            {
                await AssertStatusAsync(HttpStatusCode.NoContent, client.DeleteAsync(GetUrl(Second, null), TestContext.Current.CancellationToken));
            }

            // One that is there already gets it.
            await AssertStatusAsync(HttpStatusCode.NoContent, client.PostAsJsonAsync(GetUrl(Second, null), new AddVirtualFolderDto(), _jsonOptions, TestContext.Current.CancellationToken));
            await AssertStatusAsync(status, client.PostAsJsonAsync("Library/VirtualFolders/Paths", new MediaPathDto { Name = Second, Path = path }, _jsonOptions, TestContext.Current.CancellationToken));
            Assert.Equal(isAllowed ? 1 : 0, (await GetSecondAsync()).Locations.Length);

            // Its options can name folders as well.
            var second = await GetSecondAsync();
            second.LibraryOptions.PathInfos = [new MediaPathInfo(path)];
            var update = new UpdateLibraryOptionsDto { Id = Guid.Parse(second.ItemId), LibraryOptions = second.LibraryOptions };
            await AssertStatusAsync(status, client.PostAsJsonAsync("Library/VirtualFolders/LibraryOptions", update, _jsonOptions, TestContext.Current.CancellationToken));
            Assert.Equal(isAllowed ? 1 : 0, (await GetSecondAsync()).Locations.Length);

            // A library can have a folder and one inside it.
            await AssertStatusAsync(HttpStatusCode.NoContent, client.PostAsJsonAsync("Library/VirtualFolders/Paths", new MediaPathDto { Name = First, Path = Path.Combine(media, "Movies", "Kids") }, _jsonOptions, TestContext.Current.CancellationToken));
        }
        finally
        {
            foreach (var library in (await GetLibrariesAsync()).Where(l => l.Name.StartsWith("one-library", StringComparison.Ordinal)))
            {
                await AssertStatusAsync(HttpStatusCode.NoContent, client.DeleteAsync(GetUrl(library.Name, null), TestContext.Current.CancellationToken));
            }
        }

        static string GetUrl(string name, string? path) => $"Library/VirtualFolders?name={name}&refreshLibrary=false" + (path is null ? string.Empty : "&paths=" + Uri.EscapeDataString(path));

        static async Task AssertStatusAsync(HttpStatusCode expected, Task<HttpResponseMessage> request)
        {
            using var response = await request;
            Assert.Equal(expected, response.StatusCode);
        }

        async Task<List<VirtualFolderInfo>> GetLibrariesAsync()
            => (await client.GetFromJsonAsync<List<VirtualFolderInfo>>("Library/VirtualFolders", _jsonOptions, TestContext.Current.CancellationToken))!;

        async Task<VirtualFolderInfo> GetSecondAsync() => (await GetLibrariesAsync()).Single(l => l.Name == Second);
    }

    // Libraries of earlier versions can share folders, and the server itself still adds some, for recordings. Their settings can be saved as
    // before, also if these do not name the folder.
    [Theory]
    [Priority(-3)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LibraryThatSharesAFolderAlready_CanBeChanged(bool isFolderInOptions)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var media = Path.Combine(_factory.Services.GetRequiredService<IServerApplicationPaths>().ProgramDataPath, "shared-media");
        var (shared, free) = (Directory.CreateDirectory(Path.Combine(media, "Shared")).FullName, Directory.CreateDirectory(Path.Combine(media, "Free")).FullName);
        try
        {
            foreach (var name in new[] { "shared-first", "shared-second" })
            {
                await libraryManager.AddVirtualFolder(name, null, new LibraryOptions { PathInfos = [new MediaPathInfo(shared)] }, false);
            }

            var library = (await client.GetFromJsonAsync<List<VirtualFolderInfo>>("Library/VirtualFolders", _jsonOptions, TestContext.Current.CancellationToken))!.Single(l => l.Name == "shared-second");
            Assert.Equal([shared], library.Locations);
            if (!isFolderInOptions)
            {
                var folder = libraryManager.GetItemById<CollectionFolder>(Guid.Parse(library.ItemId))!;
                folder.UpdateLibraryOptions(new LibraryOptions());
            }

            library.LibraryOptions.PathInfos = [new MediaPathInfo(shared), new MediaPathInfo(free)];
            using var response = await client.PostAsJsonAsync("Library/VirtualFolders/LibraryOptions", new UpdateLibraryOptionsDto { Id = Guid.Parse(library.ItemId), LibraryOptions = library.LibraryOptions }, _jsonOptions, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        finally
        {
            foreach (var name in new[] { "shared-first", "shared-second" })
            {
                using var cleanup = await client.DeleteAsync($"Library/VirtualFolders?name={name}&refreshLibrary=false", TestContext.Current.CancellationToken);
            }
        }
    }

    // The file is empty if the server was stopped while it was written.
    [Fact]
    [Priority(-3)]
    public async Task BrokenShortcutOfALibrary_DoesNotKeepOthersFromGettingFolders()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));
        var paths = _factory.Services.GetRequiredService<IServerApplicationPaths>();
        var broken = Directory.CreateDirectory(Path.Combine(paths.DefaultUserViewsPath, "broken-shortcut")).FullName;
        await File.WriteAllTextAsync(Path.Combine(broken, "Media.mblink"), string.Empty, TestContext.Current.CancellationToken);
        var media = Directory.CreateDirectory(Path.Combine(paths.ProgramDataPath, "broken-shortcut-media")).FullName;
        try
        {
            using var response = await client.PostAsJsonAsync($"Library/VirtualFolders?name=next-to-broken&refreshLibrary=false&paths={Uri.EscapeDataString(media)}", new AddVirtualFolderDto(), _jsonOptions, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

            // Nor the library itself.
            var other = Directory.CreateDirectory(Path.Combine(paths.ProgramDataPath, "broken-shortcut-other")).FullName;
            using var added = await client.PostAsJsonAsync("Library/VirtualFolders/Paths", new MediaPathDto { Name = "broken-shortcut", Path = other }, _jsonOptions, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, added.StatusCode);
        }
        finally
        {
            foreach (var name in new[] { "next-to-broken", "broken-shortcut" })
            {
                using var cleanup = await client.DeleteAsync($"Library/VirtualFolders?name={name}&refreshLibrary=false", TestContext.Current.CancellationToken);
            }
        }
    }

    // One of two new folders is refused. Whoever leaves that one out and tries again must not get the other one twice.
    [Fact]
    [Priority(-3)]
    public async Task UpdateLibraryOptions_WithARefusedFolder_AddsNoneOfThem()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));
        var media = Path.Combine(_factory.Services.GetRequiredService<IServerApplicationPaths>().ProgramDataPath, "refused-media");
        var (free, taken) = (Directory.CreateDirectory(Path.Combine(media, "Free")).FullName, Directory.CreateDirectory(Path.Combine(media, "Taken")).FullName);
        try
        {
            using var first = await client.PostAsJsonAsync($"Library/VirtualFolders?name=refused-first&refreshLibrary=false&paths={Uri.EscapeDataString(taken)}", new AddVirtualFolderDto(), _jsonOptions, TestContext.Current.CancellationToken);
            using var second = await client.PostAsJsonAsync("Library/VirtualFolders?name=refused-second&refreshLibrary=false", new AddVirtualFolderDto(), _jsonOptions, TestContext.Current.CancellationToken);

            Assert.Equal((HttpStatusCode.BadRequest, 0), await UpdateAsync(free, taken));
            Assert.Equal((HttpStatusCode.NoContent, 1), await UpdateAsync(free));
        }
        finally
        {
            foreach (var name in new[] { "refused-first", "refused-second" })
            {
                using var cleanup = await client.DeleteAsync($"Library/VirtualFolders?name={name}&refreshLibrary=false", TestContext.Current.CancellationToken);
            }
        }

        async Task<(HttpStatusCode Status, int Folders)> UpdateAsync(params string[] paths)
        {
            var library = await GetLibraryAsync();
            library.LibraryOptions.PathInfos = Array.ConvertAll(paths, p => new MediaPathInfo(p));
            using var response = await client.PostAsJsonAsync("Library/VirtualFolders/LibraryOptions", new UpdateLibraryOptionsDto { Id = Guid.Parse(library.ItemId), LibraryOptions = library.LibraryOptions }, _jsonOptions, TestContext.Current.CancellationToken);
            return (response.StatusCode, (await GetLibraryAsync()).Locations.Length);
        }

        async Task<VirtualFolderInfo> GetLibraryAsync()
            => (await client.GetFromJsonAsync<List<VirtualFolderInfo>>("Library/VirtualFolders", _jsonOptions, TestContext.Current.CancellationToken))!.Single(l => l.Name == "refused-second");
    }

    [Fact]
    [Priority(-1)]
    public async Task Post_NewVirtualFolder_NotFound()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var body = new AddVirtualFolderDto()
        {
            LibraryOptions = new LibraryOptions()
            {
                Enabled = false
            }
        };

        using var response = await client.PostAsJsonAsync("Library/VirtualFolders?name=test&refreshLibrary=true", body, _jsonOptions, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    [Priority(-2)]
    public async Task UpdateLibraryOptions_Invalid_NotFound()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var body = new UpdateLibraryOptionsDto()
        {
            Id = Guid.NewGuid(),
            LibraryOptions = new LibraryOptions()
        };

        using var response = await client.PostAsJsonAsync("Library/VirtualFolders/LibraryOptions", body, _jsonOptions, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    [Priority(-2)]
    public async Task UpdateLibraryOptions_Valid_Success()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var createBody = new AddVirtualFolderDto()
        {
            LibraryOptions = new LibraryOptions()
            {
                Enabled = false
            }
        };

        using var createResponse = await client.PostAsJsonAsync("Library/VirtualFolders?name=test&refreshLibrary=true", createBody, _jsonOptions, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, createResponse.StatusCode);

        await Task.Delay(2000, TestContext.Current.CancellationToken).ConfigureAwait(true);

        using var response = await client.GetAsync("Library/VirtualFolders", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var library = await response.Content.ReadFromJsonAsAsyncEnumerable<VirtualFolderInfo>(_jsonOptions, TestContext.Current.CancellationToken)
            .FirstOrDefaultAsync(x => string.Equals(x?.Name, "test", StringComparison.Ordinal), TestContext.Current.CancellationToken);
        Assert.NotNull(library);

        var options = library.LibraryOptions;
        Assert.NotNull(options);
        Assert.False(options.Enabled);
        options.Enabled = true;

        var body = new UpdateLibraryOptionsDto()
        {
            Id = Guid.Parse(library.ItemId),
            LibraryOptions = options
        };

        using var response2 = await client.PostAsJsonAsync("Library/VirtualFolders/LibraryOptions", body, _jsonOptions, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, response2.StatusCode);
    }

    [Fact]
    [Priority(1)]
    public async Task DeleteLibrary_Invalid_NotFound()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        using var response = await client.DeleteAsync("Library/VirtualFolders?name=doesntExist", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [Priority(1)]
    [InlineData("..")]
    [InlineData("../..")]
    [InlineData(".")]
    [InlineData("test/../..")]
    [InlineData("/var/lib/jellyfin/data")]
    public async Task DeleteLibrary_PathTraversal_NotFound(string name)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        using var response = await client.DeleteAsync($"Library/VirtualFolders?name={Uri.EscapeDataString(name)}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [Priority(1)]
    [InlineData("..")]
    [InlineData("../..")]
    [InlineData(".")]
    [InlineData("test/../..")]
    [InlineData("/var/lib/jellyfin/data")]
    public async Task RenameLibrary_PathTraversalNewName_BadRequest(string newName)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        using var response = await client.PostAsync(
            $"Library/VirtualFolders/Name?name=test&newName={Uri.EscapeDataString(newName)}",
            null,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [Priority(1)]
    [InlineData("..")]
    [InlineData("../..")]
    [InlineData("/var/lib/jellyfin/data")]
    public async Task RenameLibrary_PathTraversalName_NotFound(string name)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        using var response = await client.PostAsync(
            $"Library/VirtualFolders/Name?name={Uri.EscapeDataString(name)}&newName=renamed",
            null,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    [Priority(1)]
    public async Task DeleteLibrary_Valid_Success()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        using var response = await client.DeleteAsync("Library/VirtualFolders?name=test&refreshLibrary=true", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    [Priority(1)]
    public async Task RenameLibrary_UserHasLibraryPreferences_RemapsLibraryId()
    {
        const string Name = "rename-prefs-old";
        const string NewName = "rename-prefs-new";

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var userManager = _factory.Services.GetRequiredService<IUserManager>();
        var rootFolderPath = _factory.Services.GetRequiredService<IServerApplicationPaths>().DefaultUserViewsPath;

        var body = new AddVirtualFolderDto() { LibraryOptions = new LibraryOptions() };
        using var createResponse = await client.PostAsJsonAsync($"Library/VirtualFolders?name={Name}&collectionType=movies&refreshLibrary=true", body, _jsonOptions, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, createResponse.StatusCode);

        var oldId = libraryManager.GetNewItemId(Path.Combine(rootFolderPath, Name), typeof(CollectionFolder));
        var newId = libraryManager.GetNewItemId(Path.Combine(rootFolderPath, NewName), typeof(CollectionFolder));
        Assert.NotEqual(oldId, newId);

        var oldLibrary = libraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().Single(f => f.Id.Equals(oldId));

        var otherId = Guid.NewGuid();
        var user = await userManager.CreateUserAsync("rename-prefs-user");
        user.SetPermission(PermissionKind.EnableAllFolders, false);
        user.SetPreference(PreferenceKind.EnabledFolders, [otherId, oldId, newId]);
        user.SetPreference(PreferenceKind.BlockedMediaFolders, [oldId]);
        user.SetPreference(PreferenceKind.EnableContentDeletionFromFolders, [oldId, otherId]);
        user.SetPreference(PreferenceKind.LatestItemExcludes, [oldId]);

        // The views built from the library take its id and name as input, so they move with it.
        var oldShadowId = libraryManager.GetShadowView(oldLibrary, oldLibrary.CollectionType, string.Empty).Id;
        var oldUserViewId = libraryManager.GetNamedView(user, oldLibrary.Name, oldId, oldLibrary.CollectionType, string.Empty).Id;
        user.SetPreference(PreferenceKind.MyMediaExcludes, [otherId.ToString(), oldId.ToString(), oldShadowId.ToString("N", CultureInfo.InvariantCulture)]);
        user.SetPreference(PreferenceKind.GroupedFolders, [oldId]);
        user.SetPreference(PreferenceKind.OrderedViews, [otherId.ToString(), oldUserViewId.ToString(), oldShadowId.ToString(), oldId.ToString()]);
        user.SetPreference(PreferenceKind.BlockedTags, ["keep"]);
        await userManager.UpdateUserAsync(user);

        using var renameResponse = await client.PostAsync(
            $"Library/VirtualFolders/Name?name={Name}&newName={NewName}&refreshLibrary=true",
            null,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, renameResponse.StatusCode);

        var reloaded = userManager.GetUserById(user.Id)!;
        Assert.Equal([otherId, newId], reloaded.GetPreferenceValues<Guid>(PreferenceKind.EnabledFolders));
        Assert.Equal([newId], reloaded.GetPreferenceValues<Guid>(PreferenceKind.BlockedMediaFolders));
        Assert.Equal([newId, otherId], reloaded.GetPreferenceValues<Guid>(PreferenceKind.EnableContentDeletionFromFolders));
        Assert.Equal([newId], reloaded.GetPreferenceValues<Guid>(PreferenceKind.LatestItemExcludes));
        // The endpoint refreshes in the background; make sure the renamed library has been picked up.
        await libraryManager.ValidateTopLibraryFolders(CancellationToken.None);
        var newLibrary = libraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().Single(f => f.Id.Equals(newId));
        var newShadowId = libraryManager.GetShadowView(newLibrary, newLibrary.CollectionType, string.Empty).Id;
        var newUserViewId = libraryManager.GetNamedView(reloaded, newLibrary.Name, newId, newLibrary.CollectionType, string.Empty).Id;
        Assert.NotEqual(oldShadowId, newShadowId);
        Assert.NotEqual(oldUserViewId, newUserViewId);
        Assert.Equal(
            [otherId.ToString(), newId.ToString(), newShadowId.ToString("N", CultureInfo.InvariantCulture)],
            reloaded.GetPreference(PreferenceKind.MyMediaExcludes));
        Assert.Equal([newId], reloaded.GetPreferenceValues<Guid>(PreferenceKind.GroupedFolders));
        Assert.Equal(
            [otherId.ToString(), newUserViewId.ToString(), newShadowId.ToString(), newId.ToString()],
            reloaded.GetPreference(PreferenceKind.OrderedViews));
        Assert.Equal(["keep"], reloaded.GetPreference(PreferenceKind.BlockedTags));

        // With the block list cleared, the enabled list alone must let the user see the renamed library.
        reloaded.SetPreference(PreferenceKind.BlockedMediaFolders, Array.Empty<Guid>());
        await userManager.UpdateUserAsync(reloaded);
        Assert.True(newLibrary.IsVisible(userManager.GetUserById(user.Id)!));

        using var cleanup = await client.DeleteAsync($"Library/VirtualFolders?name={NewName}&refreshLibrary=false", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, cleanup.StatusCode);
    }

    [Fact]
    [Priority(1)]
    public async Task RenameLibrary_CapitalizationOnly_LeavesPreferencesAlone()
    {
        const string Name = "rename-case-test";

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var userManager = _factory.Services.GetRequiredService<IUserManager>();
        var rootFolderPath = _factory.Services.GetRequiredService<IServerApplicationPaths>().DefaultUserViewsPath;

        var body = new AddVirtualFolderDto() { LibraryOptions = new LibraryOptions() };
        using var createResponse = await client.PostAsJsonAsync($"Library/VirtualFolders?name={Name}&refreshLibrary=false", body, _jsonOptions, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, createResponse.StatusCode);

        var oldId = libraryManager.GetNewItemId(Path.Combine(rootFolderPath, Name), typeof(CollectionFolder));
        var newId = libraryManager.GetNewItemId(Path.Combine(rootFolderPath, Name.ToUpperInvariant()), typeof(CollectionFolder));
        var oldLibrary = libraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().Single(f => f.Id.Equals(oldId));
        var oldShadowId = libraryManager.GetShadowView(oldLibrary, oldLibrary.CollectionType, string.Empty).Id;
        var newShadowId = libraryManager.GetShadowViewId(Name.ToUpperInvariant(), newId, oldLibrary.CollectionType);

        var user = await userManager.CreateUserAsync("rename-case-user");
        user.SetPreference(PreferenceKind.EnabledFolders, [oldId]);
        user.SetPreference(PreferenceKind.MyMediaExcludes, [oldShadowId]);
        await userManager.UpdateUserAsync(user);

        using var renameResponse = await client.PostAsync(
            $"Library/VirtualFolders/Name?name={Name}&newName={Name.ToUpperInvariant()}&refreshLibrary=false",
            null,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, renameResponse.StatusCode);

        Assert.Equal([newId], userManager.GetUserById(user.Id)!.GetPreferenceValues<Guid>(PreferenceKind.EnabledFolders));
        Assert.Equal([newShadowId], userManager.GetUserById(user.Id)!.GetPreferenceValues<Guid>(PreferenceKind.MyMediaExcludes));

        using var cleanup = await client.DeleteAsync($"Library/VirtualFolders?name={Name.ToUpperInvariant()}&refreshLibrary=false", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, cleanup.StatusCode);
    }
}
