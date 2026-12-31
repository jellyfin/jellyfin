using System;
using System.Collections.Generic;
using System.Linq;
using Emby.Server.Implementations.Library;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.Library;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

public class UserViewManagerTests
{
    private readonly User _user = new("test", "auth-provider", "reset-provider");
    private readonly Mock<ILibraryManager> _libraryManager = new();
    private readonly UserViewManager _userViewManager;

    public UserViewManagerTests()
    {
        var playlistsFolder = new CollectionFolder
        {
            Id = Guid.NewGuid(),
            Name = "Playlists",
            CollectionType = CollectionType.playlists,
            PhysicalFolderIds = [Guid.NewGuid()]
        };
        var root = new Mock<UserRootFolder>();
        root.Setup(r => r.GetChildren(_user, true, null)).Returns([playlistsFolder]);
        _libraryManager.Setup(l => l.GetUserRootFolder()).Returns(root.Object);
        _libraryManager.Setup(l => l.GetNamedView(_user, playlistsFolder.Name, playlistsFolder.Id, CollectionType.playlists, null!))
            .Returns(new UserView { Id = Guid.NewGuid(), Name = playlistsFolder.Name });

        var config = new Mock<IServerConfigurationManager>();
        config.Setup(c => c.Configuration).Returns(new ServerConfiguration());
        _userViewManager = new UserViewManager(
            _libraryManager.Object,
            Mock.Of<ILocalizationManager>(),
            Mock.Of<IChannelManager>(),
            Mock.Of<ILiveTvManager>(),
            config.Object);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(19, true)]
    [InlineData(20, true)]
    [InlineData(100, true)]
    [InlineData(100, false)]
    public void GetUserViews_ShowsPlaylistsWhenOneIsVisible(int hiddenPlaylists, bool addVisible)
    {
        var playlists = Enumerable.Range(0, hiddenPlaylists).Select(_ => CreatePlaylist(false)).ToList();
        if (addVisible)
        {
            playlists.Add(CreatePlaylist(true));
        }

        SetupPlaylists(playlists);

        Assert.Equal(addVisible ? ["Playlists"] : [], GetViewNames());
    }

    [Fact]
    public void GetUserViews_VisiblePlaylistInCache_DoesNotLoadAllPlaylists()
    {
        SetupPlaylists(Enumerable.Range(0, 100).Select(_ => CreatePlaylist(true)).ToList());

        Assert.Equal(["Playlists"], GetViewNames());
        _libraryManager.Verify(l => l.GetItemList(It.IsAny<InternalItemsQuery>()), Times.Never);
        _libraryManager.Verify(l => l.GetItemById(It.IsAny<Guid>()), Times.Once);
    }

    private Playlist CreatePlaylist(bool visible)
    {
        var playlist = new Mock<Playlist>();
        playlist.Setup(p => p.IsVisible(_user, false)).Returns(visible);
        playlist.Object.Id = Guid.NewGuid();

        return playlist.Object;
    }

    private void SetupPlaylists(List<Playlist> playlists)
    {
        _libraryManager.Setup(l => l.GetItemIds(It.IsAny<InternalItemsQuery>())).Returns(playlists.Select(p => p.Id).ToList());
        _libraryManager.Setup(l => l.GetItemList(It.IsAny<InternalItemsQuery>())).Returns(playlists);
        _libraryManager.Setup(l => l.GetItemById(It.IsAny<Guid>())).Returns((Guid id) => playlists.Find(p => p.Id.Equals(id)));
    }

    private IEnumerable<string> GetViewNames()
        => _userViewManager.GetUserViews(new UserViewQuery { User = _user, IncludeExternalContent = false, IncludeHidden = true }).Select(v => v.Name);
}
