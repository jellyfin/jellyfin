using System;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Collections;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Collections;

[Collection("LibraryManagerTests")]
public sealed class CollectionManagerRatingTests : IDisposable
{
    private readonly ILibraryManager _previousLibraryManager = BaseItem.LibraryManager;
    private readonly ILocalizationManager _previousLocalizationManager = BaseItem.LocalizationManager;
    private readonly Mock<ILibraryManager> _libraryManagerMock = new();
    private readonly CollectionManager _collectionManager;

    public CollectionManagerRatingTests()
    {
        _libraryManagerMock
            .Setup(l => l.UpdateItemAsync(It.IsAny<BaseItem>(), It.IsAny<BaseItem>(), It.IsAny<ItemUpdateType>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        BaseItem.LibraryManager = _libraryManagerMock.Object;

        var localizationManagerMock = new Mock<ILocalizationManager>();
        localizationManagerMock
            .Setup(l => l.GetRatingScore(It.IsAny<string>(), It.IsAny<string>()))
            .Returns(new ParentalRatingScore(10, 0));
        BaseItem.LocalizationManager = localizationManagerMock.Object;

        _collectionManager = new CollectionManager(
            _libraryManagerMock.Object,
            Mock.Of<IApplicationPaths>(),
            localizationManagerMock.Object,
            Mock.Of<IFileSystem>(),
            Mock.Of<ILibraryMonitor>(),
            NullLoggerFactory.Instance,
            Mock.Of<IProviderManager>(),
            Mock.Of<ILinkedChildrenService>());
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager;
        BaseItem.LocalizationManager = _previousLocalizationManager;
    }

    [Fact]
    public async Task AddToCollectionAsync_UnlockedCollection_TakesRatingFromItems()
    {
        var collection = CreateCollection();
        var movie = CreateMovie("PG-13");

        await AddAsync(collection, movie);

        Assert.Equal("PG-13", collection.OfficialRating);
    }

    [Fact]
    public async Task AddToCollectionAsync_OfficialRatingFieldLocked_KeepsRatingEmpty()
    {
        var collection = CreateCollection();
        collection.LockedFields = [MetadataField.OfficialRating];
        var movie = CreateMovie("PG-13");

        await AddAsync(collection, movie);

        Assert.Null(collection.OfficialRating);
    }

    [Fact]
    public async Task AddToCollectionAsync_FieldLockedWithRatingSet_KeepsThatRating()
    {
        var collection = CreateCollection();
        collection.OfficialRating = "R";
        collection.LockedFields = [MetadataField.OfficialRating];
        var movie = CreateMovie("PG-13");

        await AddAsync(collection, movie);

        Assert.Equal("R", collection.OfficialRating);
    }

    [Fact]
    public async Task AddToCollectionAsync_CollectionLocked_KeepsRatingEmpty()
    {
        var collection = CreateCollection();
        collection.IsLocked = true;
        var movie = CreateMovie("PG-13");

        await AddAsync(collection, movie);

        Assert.Null(collection.OfficialRating);
    }

    private static BoxSet CreateCollection()
        => new() { Id = Guid.NewGuid(), PreferredMetadataCountryCode = "US" };

    private static Movie CreateMovie(string officialRating)
        => new() { Id = Guid.NewGuid(), OfficialRating = officialRating };

    private async Task AddAsync(BoxSet collection, Movie movie)
    {
        _libraryManagerMock.Setup(l => l.GetItemById(collection.Id)).Returns(collection);
        _libraryManagerMock.Setup(l => l.GetItemById(movie.Id)).Returns(movie);

        await _collectionManager.AddToCollectionAsync(collection.Id, [movie.Id]);
    }
}
