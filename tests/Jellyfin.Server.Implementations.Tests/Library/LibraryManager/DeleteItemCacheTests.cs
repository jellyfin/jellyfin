using System;
using System.Collections.Generic;
using AutoFixture;
using AutoFixture.AutoMoq;
using Emby.Naming.Common;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Controller.Sorting;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library.LibraryManager;

[Collection("LibraryManagerTests")]
public sealed class DeleteItemCacheTests : IDisposable
{
    private readonly Emby.Server.Implementations.Library.LibraryManager _libraryManager;
    private readonly ILibraryManager? _previousLibraryManager;
    private readonly IServerConfigurationManager? _previousConfigurationManager;
    private readonly IMediaSourceManager? _previousMediaSourceManager;
    private readonly IMediaSegmentManager? _previousMediaSegmentManager;

    public DeleteItemCacheTests()
    {
        var fixture = new Fixture().Customize(new AutoMoqCustomization());
        fixture.Register(() => new NamingOptions());
        var configurationManager = fixture.Freeze<Mock<IServerConfigurationManager>>();
        configurationManager.Setup(c => c.ApplicationPaths.ProgramDataPath).Returns("/data");
        configurationManager.Setup(c => c.ApplicationPaths.InternalMetadataPath).Returns("/data/metadata");

        _libraryManager = fixture.Build<Emby.Server.Implementations.Library.LibraryManager>()
            .Do(s => s.AddParts(
                fixture.Create<IEnumerable<IResolverIgnoreRule>>(),
                [],
                fixture.Create<IEnumerable<IIntroProvider>>(),
                fixture.Create<IEnumerable<IBaseItemComparer>>(),
                fixture.Create<IEnumerable<ILibraryPostScanTask>>()))
            .Create();

        // BaseItem resolves these through process-wide statics; restored in Dispose.
        _previousLibraryManager = BaseItem.LibraryManager;
        _previousConfigurationManager = BaseItem.ConfigurationManager;
        BaseItem.LibraryManager = _libraryManager;
        BaseItem.ConfigurationManager = configurationManager.Object;
        _previousMediaSourceManager = BaseItem.MediaSourceManager;
        _previousMediaSegmentManager = BaseItem.MediaSegmentManager;
        BaseItem.MediaSourceManager = fixture.Create<IMediaSourceManager>();
        BaseItem.MediaSegmentManager = fixture.Create<IMediaSegmentManager>();
        Video.RecordingsManager ??= fixture.Create<IRecordingsManager>();
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager!;
        BaseItem.ConfigurationManager = _previousConfigurationManager!;
        BaseItem.MediaSourceManager = _previousMediaSourceManager!;
        BaseItem.MediaSegmentManager = _previousMediaSegmentManager!;
    }

    [Fact]
    public void DeleteItem_OwnedItemsInCache_RemovesThemFromTheCache()
    {
        var (movie, trailer, ownedByTrailer, otherTrailer) = RegisterMovieWithExtras();

        _libraryManager.DeleteItem(movie, new DeleteOptions { DeleteFileLocation = false });

        Assert.NotSame(trailer, _libraryManager.GetItemById(trailer.Id));
        Assert.NotSame(ownedByTrailer, _libraryManager.GetItemById(ownedByTrailer.Id));
        Assert.Same(otherTrailer, _libraryManager.GetItemById(otherTrailer.Id));
    }

    [Fact]
    public void DeleteItemsUnsafeFast_OwnedItemsInCache_RemovesThemFromTheCache()
    {
        var (movie, trailer, ownedByTrailer, otherTrailer) = RegisterMovieWithExtras();

        _libraryManager.DeleteItemsUnsafeFast([movie]);

        Assert.NotSame(trailer, _libraryManager.GetItemById(trailer.Id));
        Assert.NotSame(ownedByTrailer, _libraryManager.GetItemById(ownedByTrailer.Id));
        Assert.Same(otherTrailer, _libraryManager.GetItemById(otherTrailer.Id));
    }

    private (Movie Movie, Trailer Trailer, Trailer OwnedByTrailer, Trailer OtherTrailer) RegisterMovieWithExtras()
    {
        var movie = new Movie { Id = Guid.NewGuid(), Name = "White Christmas", Path = "/media/White Christmas.mkv" };
        var trailer = new Trailer { Id = Guid.NewGuid(), OwnerId = movie.Id, Path = "/media/White Christmas-trailer.mkv" };
        var ownedByTrailer = new Trailer { Id = Guid.NewGuid(), OwnerId = trailer.Id, Path = "/media/White Christmas-trailer.part2.mkv" };
        var otherTrailer = new Trailer { Id = Guid.NewGuid(), OwnerId = Guid.NewGuid(), Path = "/media/Holiday Inn-trailer.mkv" };
        foreach (var item in new BaseItem[] { movie, trailer, ownedByTrailer, otherTrailer })
        {
            _libraryManager.RegisterItem(item);
        }

        return (movie, trailer, ownedByTrailer, otherTrailer);
    }
}
