using System;
using System.Linq;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;

namespace Jellyfin.Controller.Tests.Entities;

[Collection("LibraryManagerTests")]
public sealed class PlaylistTests : IDisposable
{
    private readonly ILibraryManager? _previousLibraryManager = BaseItem.LibraryManager;
    private readonly IFileSystem? _previousFileSystem = BaseItem.FileSystem;
    private readonly IServerConfigurationManager? _previousConfigManager = BaseItem.ConfigurationManager;

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager;
        BaseItem.FileSystem = _previousFileSystem;
        BaseItem.ConfigurationManager = _previousConfigManager;
    }

    [Fact]
    public void IsVisible_PlaylistWithNothingLeftInIt_IsHidden()
    {
        // The SQL parental filter hides a container whose every member is blocked, so a listing
        // built in memory has to reach the same answer.
        var blocked = new Movie { Id = Guid.NewGuid(), Name = "Movie" };
        SetupLibrary(blocked);

        Assert.False(BuildPlaylist(blocked).IsVisible(BuildRestrictedUser()));
    }

    [Fact]
    public void IsVisible_PlaylistWithOneAllowedItem_StaysVisible()
    {
        var blocked = new Movie { Id = Guid.NewGuid(), Name = "Movie" };
        var allowed = new Audio { Id = Guid.NewGuid(), Name = "Song" };
        SetupLibrary(blocked, allowed);

        Assert.True(BuildPlaylist(blocked, allowed).IsVisible(BuildRestrictedUser()));
    }

    [Fact]
    public void IsVisible_UnrestrictedUser_LeavesTheItemsUnresolved()
    {
        var blocked = new Movie { Id = Guid.NewGuid(), Name = "Movie" };
        var libraryManager = SetupLibrary(blocked);
        var user = new User("user", "auth-provider", "reset-provider");

        Assert.True(BuildPlaylist(blocked).IsVisible(user));

        // Resolving a playlist's items is a query per playlist; nothing may run it for a user no
        // rating keeps anything from.
        libraryManager.Verify(x => x.GetItemList(It.IsAny<InternalItemsQuery>()), Times.Never);
    }

    [Fact]
    public void IsVisible_PublicPlaylistWithAllowedTagChild_IsVisibleToAllowedTagUser()
    {
        var allowed = new Audio { Id = Guid.NewGuid(), Name = "Song", Tags = ["kids"] };
        var untagged = new Audio { Id = Guid.NewGuid(), Name = "Other" };
        SetupLibrary(allowed, untagged);

        var playlist = BuildSharedPlaylist(Guid.NewGuid(), openAccess: true, allowed, untagged);
        var user = BuildAllowedTagsUser(["kids"]);

        Assert.True(playlist.IsVisible(user));
    }

    [Fact]
    public void IsVisible_PublicPlaylistWithNoAllowedTagChild_IsHiddenFromAllowedTagUser()
    {
        var untagged = new Audio { Id = Guid.NewGuid(), Name = "Other" };
        SetupLibrary(untagged);

        var playlist = BuildSharedPlaylist(Guid.NewGuid(), openAccess: true, untagged);
        var user = BuildAllowedTagsUser(["kids"]);

        Assert.False(playlist.IsVisible(user));
    }

    [Fact]
    public void IsVisible_EmptyPublicPlaylist_IsHiddenFromNonOwnerAllowedTagUser()
    {
        SetupLibrary();

        var playlist = BuildSharedPlaylist(Guid.NewGuid(), openAccess: true);
        var user = BuildAllowedTagsUser(["kids"]);

        Assert.False(playlist.IsVisible(user));
    }

    [Fact]
    public void IsVisible_PublicPlaylistWithBlockedTagOnSelf_IsHiddenEvenWithAllowedChild()
    {
        var allowed = new Audio { Id = Guid.NewGuid(), Name = "Song", Tags = ["kids"] };
        SetupLibrary(allowed);

        var playlist = BuildSharedPlaylist(Guid.NewGuid(), openAccess: true, allowed);
        playlist.Tags = ["nsfw"];

        var user = BuildAllowedTagsUser(["kids"], blockedTags: ["nsfw"]);

        Assert.False(playlist.IsVisible(user));
    }

    [Fact]
    public void IsVisible_PublicPlaylistWithAllowedTagChildThatIsAlsoBlocked_IsHidden()
    {
        var blockedAllowed = new Audio { Id = Guid.NewGuid(), Name = "Song", Tags = ["kids", "nsfw"] };
        SetupLibrary(blockedAllowed);

        var playlist = BuildSharedPlaylist(Guid.NewGuid(), openAccess: true, blockedAllowed);
        var user = BuildAllowedTagsUser(["kids"], blockedTags: ["nsfw"]);

        Assert.False(playlist.IsVisible(user));
    }

    [Fact]
    public void IsVisible_OwnedEmptyPlaylist_StaysVisibleToOwnerWithAllowedTags()
    {
        SetupLibrary();

        var owner = BuildAllowedTagsUser(["kids"]);
        var playlist = BuildSharedPlaylist(owner.Id, openAccess: false);

        Assert.True(playlist.IsVisible(owner));
    }

    private static Mock<ILibraryManager> SetupLibrary(params BaseItem[] items)
    {
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager
            .Setup(x => x.GetItemList(It.IsAny<InternalItemsQuery>()))
            .Returns(items);
        libraryManager
            .Setup(x => x.GetCollectionFolders(It.IsAny<BaseItem>()))
            .Returns([]);
        BaseItem.LibraryManager = libraryManager.Object;

        return libraryManager;
    }

    private static Playlist BuildPlaylist(params BaseItem[] items)
    {
        // An empty path keeps the playlist out of the shared-playlist branch.
        return new Playlist
        {
            Id = Guid.NewGuid(),
            Name = "Playlist",
            LinkedChildren = items.Select(LinkedChild.Create).ToArray()
        };
    }

    private static Playlist BuildSharedPlaylist(Guid ownerUserId, bool openAccess, params BaseItem[] items)
    {
        // Configure FileSystem + ConfigurationManager so IsSharedItem evaluates true.
        var fileSystem = new Mock<IFileSystem>();
        fileSystem
            .Setup(x => x.ContainsSubPath("/data", "/data/playlists/shared"))
            .Returns(true);
        BaseItem.FileSystem = fileSystem.Object;

        var appPaths = new Mock<IServerApplicationPaths>();
        appPaths.Setup(x => x.DataPath).Returns("/data");

        var configManager = new Mock<IServerConfigurationManager>();
        configManager.Setup(x => x.ApplicationPaths).Returns(appPaths.Object);
        BaseItem.ConfigurationManager = configManager.Object;

        return new Playlist
        {
            Id = Guid.NewGuid(),
            Name = "Shared Playlist",
            Path = "/data/playlists/shared",
            OwnerUserId = ownerUserId,
            OpenAccess = openAccess,
            LinkedChildren = items.Select(LinkedChild.Create).ToArray()
        };
    }

    private static User BuildAllowedTagsUser(string[] allowedTags, string[]? blockedTags = null)
    {
        var user = new User("user", "auth-provider", "reset-provider");
        user.SetPreference(PreferenceKind.AllowedTags, allowedTags);
        if (blockedTags is not null)
        {
            user.SetPreference(PreferenceKind.BlockedTags, blockedTags);
        }

        return user;
    }

    private static User BuildRestrictedUser()
    {
        var user = new User("user", "auth-provider", "reset-provider") { MaxParentalRatingScore = 5 };
        user.SetPreference(PreferenceKind.BlockUnratedItems, new[] { UnratedItem.Movie });

        return user;
    }
}
