using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Api.Helpers;
using Jellyfin.Api.Models.ScannerDtos;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Helpers;

public class ScanProgressHelperTests
{
    private static readonly Guid _movies = Guid.NewGuid();
    private static readonly Guid _folder = Guid.NewGuid();
    private static readonly Guid _shows = Guid.NewGuid();

    private readonly Movie _movie = new() { Id = Guid.NewGuid(), Path = "/media/movies/alien/alien.mkv" };
    private readonly CollectionFolder _library = new() { Id = _movies, PhysicalFolderIds = [_folder] };

    [Fact]
    public void Describe_RunningAndQueued()
    {
        var started = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var running = Scan(new ScanRequest { Mode = ScanMode.ScanAll }, _movies, _shows) with
        {
            StartedUtc = started,
            Progress = new ScanProgress
            {
                CorrelationId = Guid.NewGuid(),
                Stage = ScanStage.Enrichment,
                Percent = 42,
                FilesFound = 6,
                Identified = 5,
                Enriched = 4,
                Persisted = 3,
                QueuedForPostProcessing = 2
            }
        };

        var result = ScanProgressHelper.Describe([running, Scan(new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = ["/media/movies"] }, _movies)]);

        Assert.Equal((running.Request.CorrelationId, ScanState.Running, ScanMode.ScanAll, started), (result[0].Id, result[0].State, result[0].Mode, result[0].StartTime));
        Assert.Equal((ScanStage.Enrichment, 42d, 6, 5, 4, 3, 2), (result[0].Stage, result[0].Progress, result[0].DetectedCount, result[0].IdentifiedCount, result[0].EnrichedCount, result[0].PersistedCount, result[0].DispatchedCount));
        Assert.Equal([_movies, _shows], result[0].LibraryIds);
        Assert.Equal((ScanState.Waiting, null, null, 0d), (result[1].State, result[1].StartTime, result[1].Stage, result[1].Progress));
        Assert.Equal(["/media/movies"], result[1].Paths);
        Assert.Equal(ScanState.Running, ScanProgressHelper.GetState(result));
        Assert.Equal(ScanState.Idle, ScanProgressHelper.GetState([]));
    }

    [Fact]
    public void Describe_Stopping()
    {
        var waiting = Scan(new ScanRequest(), _movies);
        var running = waiting with { StartedUtc = DateTime.UtcNow };
        var stopping = running with { IsStopping = true };

        Assert.Equal(ScanState.Stopping, Assert.Single(ScanProgressHelper.Describe([stopping])).State);
        Assert.Equal(ScanState.Stopping, ScanProgressHelper.GetState(ScanProgressHelper.Describe([stopping, waiting])));

        // Another one goes on.
        Assert.Equal(ScanState.Running, ScanProgressHelper.GetState(ScanProgressHelper.Describe([stopping, running])));
    }

    [Fact]
    public void FindForItem_InLibraryScans()
    {
        Assert.True(IsFound(_movie, new ScanRequest { Mode = ScanMode.ScanAll }, _movies, _shows));
        Assert.True(IsFound(_library, new ScanRequest { LibraryIds = [_movies] }, _movies));
        Assert.False(IsFound(_movie, new ScanRequest { LibraryIds = [_shows] }, _shows));
        Assert.False(IsFound(_library, new ScanRequest { LibraryIds = [_shows] }, _shows));
    }

    [Theory]
    [InlineData("/media/movies/alien/alien.mkv", true)]
    [InlineData("/media/movies/alien", true)]
    [InlineData("/media/movies/alien 2", false)]
    public void FindForItem_InPathScans(string path, bool expected)
        => Assert.Equal(expected, IsFound(_movie, new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [path] }, _movies));

    [Theory]
    [InlineData(ScanMode.EnrichMetadata)]
    [InlineData(ScanMode.EnrichImages)]
    public void FindForItem_InItemScans(ScanMode mode)
    {
        Assert.True(IsFound(_movie, new ScanRequest { Mode = mode, ItemIds = [_movie.Id] }, _movies));
        Assert.True(IsFound(_library, new ScanRequest { Mode = mode, ItemIds = [_folder] }, _movies));

        // Another item of the same library.
        Assert.False(IsFound(_movie, new ScanRequest { Mode = mode, ItemIds = [Guid.NewGuid()] }, _movies));
        Assert.False(IsFound(_library, new ScanRequest { Mode = mode, ItemIds = [_movie.Id] }, _movies));
    }

    [Theory]
    [InlineData(ScanMode.EnrichMetadata)]
    [InlineData(ScanMode.EnrichImages)]
    public void FindForItem_InRefreshOfItsArtistWithoutAFolder(ScanMode mode)
    {
        var artist = Guid.NewGuid();
        var album = new MusicAlbum { Id = Guid.NewGuid(), Path = "/media/music/artist/album" };
        var refresh = Scan(new ScanRequest { Mode = mode, ItemIds = [artist] });

        // The scanner lists the albums that a refresh of the artist includes. They are in folders of their own.
        Assert.True(IsFound(album, refresh with { ItemIds = [artist, album.Id] }));
        Assert.False(IsFound(album, refresh));
    }

    [Fact]
    public void Describe_ItemsThatARefreshIncludes()
    {
        var (artist, album) = (Guid.NewGuid(), Guid.NewGuid());
        var refresh = Scan(new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [artist] }) with { ItemIds = [artist, album] };

        Assert.Equal([artist, album], Assert.Single(ScanProgressHelper.Describe([refresh])).ItemIds);
    }

    private static ActiveScan Scan(ScanRequest request, params Guid[] libraryIds) => new() { Request = request, LibraryIds = libraryIds, ItemIds = request.ItemIds };

    private bool IsFound(BaseItem item, ScanRequest request, params Guid[] libraryIds) => IsFound(item, Scan(request, libraryIds));

    private bool IsFound(BaseItem item, ActiveScan scan)
    {
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(m => m.GetCollectionFolders(It.IsAny<BaseItem>())).Returns([]);
        libraryManager.Setup(m => m.GetCollectionFolders(_movie)).Returns([_library]);
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(f => f.AreEqual(It.IsAny<string>(), It.IsAny<string>())).Returns((string a, string b) => a == b);
        fileSystem.Setup(f => f.ContainsSubPath(It.IsAny<string>(), It.IsAny<string>())).Returns((string parent, string path) => path.StartsWith(parent + "/", StringComparison.Ordinal));
        IReadOnlyList<ActiveScan> scans = [scan];
        return ScanProgressHelper.FindForItem(scans, item, libraryManager.Object, fileSystem.Object).Count > 0;
    }
}
