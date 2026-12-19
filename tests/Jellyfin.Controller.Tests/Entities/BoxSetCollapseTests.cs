using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Querying;
using Moq;
using Xunit;

namespace Jellyfin.Controller.Tests.Entities;

[Collection("LibraryManagerTests")]
public sealed class BoxSetCollapseTests : IDisposable
{
    private readonly ILibraryManager? _previousLibraryManager = BaseItem.LibraryManager;
    private readonly IServerConfigurationManager? _previousConfigurationManager = BaseItem.ConfigurationManager;
    private readonly ICollectionManager? _previousCollectionManager = Folder.CollectionManager;

    private readonly Movie _movieInBoxSet = new() { Id = Guid.NewGuid(), Name = "Movie in a collection" };
    private readonly Movie _otherMovie = new() { Id = Guid.NewGuid(), Name = "Other movie" };
    private readonly BoxSet _boxSet = new() { Id = Guid.NewGuid(), Name = "Collection" };
    private readonly User _user = new("user", "auth-provider", "reset-provider");

    public BoxSetCollapseTests()
    {
        BaseItem.LibraryManager = Mock.Of<ILibraryManager>();

        var configurationManager = new Mock<IServerConfigurationManager>();
        configurationManager
            .Setup(x => x.Configuration)
            .Returns(new ServerConfiguration { EnableGroupingMoviesIntoCollections = true, EnableGroupingShowsIntoCollections = true });
        BaseItem.ConfigurationManager = configurationManager.Object;

        // Replaces the movie that belongs to the box set with the box set itself
        var collectionManager = new Mock<ICollectionManager>();
        collectionManager
            .Setup(x => x.CollapseItemsWithinBoxSets(It.IsAny<IEnumerable<BaseItem>>(), It.IsAny<User>()))
            .Returns((IEnumerable<BaseItem> items, User _) => items
                .Select(i => i.Id.Equals(_movieInBoxSet.Id) ? _boxSet : i)
                .Distinct()
                .ToList());
        Folder.CollectionManager = collectionManager.Object;
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager;
        BaseItem.ConfigurationManager = _previousConfigurationManager;
        Folder.CollectionManager = _previousCollectionManager;
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    public void PostFilterAndSort_Playlist_KeepsItemsThatBelongToABoxSet(bool? collapseBoxSetItems)
    {
        var playlist = new TestPlaylist();

        var result = playlist.FilterAndSort([_movieInBoxSet, _otherMovie], new InternalItemsQuery(_user) { CollapseBoxSetItems = collapseBoxSetItems });

        Assert.Equal([_movieInBoxSet.Id, _otherMovie.Id], result.Items.Select(i => i.Id));
    }

    [Fact]
    public void PostFilterAndSort_Folder_CollapsesItemsIntoTheirBoxSet()
    {
        var folder = new TestFolder();

        var result = folder.FilterAndSort([_movieInBoxSet, _otherMovie], new InternalItemsQuery(_user));

        Assert.Equal([_boxSet.Id, _otherMovie.Id], result.Items.Select(i => i.Id));
    }

    private sealed class TestPlaylist : Playlist
    {
        public QueryResult<BaseItem> FilterAndSort(IEnumerable<BaseItem> items, InternalItemsQuery query)
            => PostFilterAndSort(items, query);
    }

    private sealed class TestFolder : Folder
    {
        public QueryResult<BaseItem> FilterAndSort(IEnumerable<BaseItem> items, InternalItemsQuery query)
            => PostFilterAndSort(items, query);
    }
}
