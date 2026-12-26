using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Orchestration.Queue;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Enrichment;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

[Collection(ServerHostTests.Name)]
public class ScanModeTests
{
    private const string E1 = "Show/Season 1/Show S01E01.mkv";
    private const string E2 = "Show/Season 1/Show S01E02.mkv";
    private const string Other = "Other/Season 1/Other S01E01.mkv";
    private const string GuestTrack = "Artist/Album/01 - Track.mp3";

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task Incremental_LooksOnlyAtWhatChanged()
    {
        var library = CreateShows();
        var seen = CountMetadataReads(library, E1, E2, Other);
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync(ScanMode.ScanChanged);
        Assert.Equal([Other, E1, E2], seen.Order(StringComparer.Ordinal));

        seen.Clear();
        host.AddFile(E2, 9999);
        host.Remove("Other");
        await host.ScanAsync(ScanMode.ScanChanged);

        // Its metadata file did not change, so it is not read again.
        Assert.Empty(seen);
        Assert.Equal([host.GetItem<Episode>(E2).Id], host.Plans.Results[0].Updated);
        Assert.DoesNotContain(host.GetItems(), i => i.Path?.Contains("Other", StringComparison.Ordinal) == true);
        Assert.Equal((0, 3), (host.LastScan!.ItemsAdded, host.LastScan.ItemsRemoved));
    }

    // A rule gets no cancellation token, so a timeout in it does not mean that the scan was cancelled.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BrokenIgnoreRule_LeavesOnlyItsFolderAsItIs(bool isTimeout)
    {
        var isBroken = false;
        var rule = new Mock<IScanIgnoreRule>();
        rule.Setup(r => r.Name).Returns("Plugin");
        rule.Setup(r => r.ShouldIgnore(It.IsAny<FileSystemMetadata>(), It.IsAny<ScanContext>())).Returns((FileSystemMetadata f, ScanContext _) =>
            isBroken && f.Name.StartsWith("Other S01", StringComparison.Ordinal) ? throw (isTimeout ? new TaskCanceledException("Broken") : new InvalidOperationException("Broken")) : false);
        await using var host = await PersistenceHost.CreateAsync(CreateShows(), services => services.AddSingleton(rule.Object));
        await host.ScanAsync();

        isBroken = true;
        host.AddFile("Show/Season 1/Show S01E03.mkv");
        var result = await host.Scanner.RunAsync(new ScanRequest { Mode = ScanMode.ScanChanged }, null, TestContext.Current.CancellationToken);

        Assert.Equal((ScanStatus.Completed, null, 1, 0), (result.Status, result.Error, result.ItemsAdded, result.ItemsRemoved));
        host.GetItem<Episode>("Show/Season 1/Show S01E03.mkv");
        host.GetItem<Episode>(Other);
        Assert.Contains("Broken", Assert.Single(host.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Full_LooksAtEverything()
    {
        var library = CreateShows();
        var seen = CountMetadataReads(library, E1, E2, Other);
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        library.SetMetadata(E1, i => i.Overview = "New");

        seen.Clear();
        await host.ScanAsync();
        Assert.Equal((3, 0), (host.LastScan!.FilesScanned, host.Plans.Results.Count));
        var identified = 0;
        host.Scanner.ProgressChanged += (_, e) => identified = e.Progress.Identified;
        await host.ScanAsync(ScanMode.ScanAll);
        Assert.Equal(3, identified);
        Assert.Empty(seen);

        // The options decide about the metadata of known files.
        await host.ScanAsync(new ScanRequest { Mode = ScanMode.ScanAll, RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllMetadata = true } });
        Assert.Equal([Other, E2], seen.Order(StringComparer.Ordinal));
        Assert.Equal("New", host.GetItem<Episode>(E1).Overview);
    }

    [Fact]
    public async Task Path_LooksOnlyAtThatFolder()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateShows());
        await host.ScanAsync();
        host.AddFile("Show/Season 1/Show S01E03.mkv");
        host.AddFile("Show/Season 2/Show S02E01.mkv");
        host.Remove(E2);
        host.AddFile("Other/Season 1/Other S01E02.mkv");
        host.Remove(Other);

        await ScanPathsAsync(host, "Show/Season 1");
        Assert.Equal([Other, E1, "Show/Season 1/Show S01E03.mkv"], GetEpisodes(host));
        Assert.Equal(host.GetItem<Season>("Show/Season 1").Id, host.GetItem<Episode>("Show/Season 1/Show S01E03.mkv").SeasonId);

        await ScanPathsAsync(host, "Show/Season 2/Show S02E01.mkv");
        Assert.Equal([Other, E1, "Show/Season 1/Show S01E03.mkv", "Show/Season 2/Show S02E01.mkv"], GetEpisodes(host));
        Assert.Equal("Show", host.GetItem<Episode>("Show/Season 2/Show S02E01.mkv").SeriesName);

        await ScanPathsAsync(host, "Other/Season 1/Other S01E02.mkv", "Other/Season 1/Other S01E01.mkv");
        Assert.DoesNotContain(Other, GetEpisodes(host));
        Assert.Equal(1, host.LastScan!.ItemsMoved);
    }

    [Fact]
    public async Task Path_FindsDeletedFoldersAndFilesOnly()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateShows());
        await host.ScanAsync();
        host.Remove("Show");

        await ScanPathsAsync(host, "Other/Season 1");
        Assert.Equal(3, GetEpisodes(host).Count);

        // The folder was moved away together with the one around it, and only one file was reported.
        await ScanPathsAsync(host, E1);
        Assert.Equal([Other], GetEpisodes(host));
        Assert.Equal(3, host.GetItems().Count);

        // Nothing to do, and nothing wrong.
        await ScanPathsAsync(host, "../Elsewhere/File.mkv");
        Assert.Equal(0, host.LastScan!.FilesScanned);
    }

    [Fact]
    public async Task Path_KeepsWhatIsOnlyHiddenByTheScope()
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, "A.mkv\nDisc (2000)/VIDEO_TS/VIDEO_TS.IFO\nDisc (2000)/VIDEO_TS/VTS_01_1.VOB\nB (2000)/B (2000).mkv"));
        await host.ScanAsync();
        host.AddFile("C.mkv");

        await ScanPathsAsync(host, "C.mkv");
        Assert.Equal(["A.mkv", "B (2000)/B (2000).mkv", "C.mkv", "Disc (2000)"], GetPaths(host));

        host.Remove("Disc (2000)");
        await ScanPathsAsync(host, "Disc (2000)/VIDEO_TS/VIDEO_TS.IFO");
        Assert.Equal(["A.mkv", "B (2000)/B (2000).mkv", "C.mkv"], GetPaths(host));
    }

    [Fact]
    public async Task MetadataOnly_RefreshesTheItemsWithoutTheFiles()
    {
        var library = CreateShows();
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        var episode = host.GetItem<Episode>(E1);
        library.SetMetadata(E1, i => i.Name = "New 1");
        library.SetMetadata(E2, i => i.Name = "New 2");
        library.SetMetadata(Other, i => i.Name = "New 3");
        host.AddFile("Show/Season 1/Show S01E03.mkv");
        host.Remove(E2);
        var options = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllMetadata = true };

        await host.ScanAsync(new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [episode.Id], RefreshOptions = options });
        Assert.Equal(("New 1", episode.SeriesId, episode.SeasonId, episode.ParentId), GetPlace(host.GetItem<Episode>(E1)));
        Assert.NotEqual("New 2", host.GetItem<Episode>(E2).Name);
        Assert.Equal([episode.Id], Assert.Single(host.Plans.Results).Updated);
        Assert.Equal(0, host.LastScan!.FilesScanned);
        Assert.Equal(3, GetEpisodes(host).Count);

        // A container with all that is in it.
        await host.ScanAsync(new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [host.GetItem<Series>("Show").Id], RefreshOptions = options });
        Assert.Equal("New 2", host.GetItem<Episode>(E2).Name);
        Assert.NotEqual("New 3", host.GetItem<Episode>(Other).Name);

        // And a library.
        await host.ScanAsync(new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [host.LibraryId], RefreshOptions = options });
        Assert.Equal("New 3", host.GetItem<Episode>(Other).Name);
        Assert.Equal(3, GetEpisodes(host).Count);

        static (string Name, Guid Series, Guid Season, Guid Parent) GetPlace(Episode item) => (item.Name, item.SeriesId, item.SeasonId, item.ParentId);
    }

    [Fact]
    public async Task MetadataOnly_OfASeries_UpdatesItsEpisodes()
    {
        var library = CreateShows();
        library.SetMetadata("Show", i => i.Name = "Old Name");
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        Assert.Equal("Old Name", host.GetItem<Episode>(E1).SeriesName);

        library.SetMetadata("Show", i => i.Name = "New Name");
        await host.ScanAsync(new ScanRequest
        {
            Mode = ScanMode.EnrichMetadata,
            ItemIds = [host.GetItem<Series>("Show").Id],
            RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllMetadata = true }
        });
        Assert.Equal(("New Name", "New Name", "New Name"), (host.GetItem<Series>("Show").Name, host.GetItem<Season>("Show/Season 1").SeriesName, host.GetItem<Episode>(E1).SeriesName));
    }

    [Fact]
    public async Task MetadataOnly_OfAMovie_IncludesItsExtras()
    {
        const string Movie = "A (2000)/A (2000).mkv";
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Movie + "\nA (2000)/trailers/Teaser.mkv\nB (2000)/B (2000).mkv"));
        await host.ScanAsync();
        var movie = host.GetItem<Movie>(Movie);
        var trailer = host.GetItem<Trailer>("A (2000)/trailers/Teaser.mkv");
        var start = DateTime.UtcNow;

        await host.ScanAsync(new ScanRequest
        {
            Mode = ScanMode.EnrichMetadata,
            ItemIds = [movie.Id],
            RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllMetadata = true }
        });

        Assert.Equal(new[] { movie.Id, trailer.Id }.Order(), host.GetItems().Where(i => i.DateLastRefreshed >= start || i.DateLastSaved >= start).Select(i => i.Id).Order());
        Assert.Equal(movie.Id, host.GetItem<Trailer>("A (2000)/trailers/Teaser.mkv").OwnerId);
    }

    [Fact]
    public async Task MetadataOnly_OfAnArtistWithoutAFolder_RefreshesTheAlbums()
    {
        const string Track = GuestTrack;
        var library = CreateGuestLibrary();
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        var guest = GetGuest(host);
        Assert.True(guest.IsAccessedByName);
        library.SetMetadata(Track, i => i.Name = "New");

        await host.ScanAsync(new ScanRequest
        {
            Mode = ScanMode.EnrichMetadata,
            ItemIds = [guest.Id],
            RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllMetadata = true }
        });

        Assert.Equal("New", host.GetItem<Audio>(Track).Name);
    }

    /// <summary>
    /// The artist is in no library, but its albums are.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task MetadataOnly_OfAnArtistWithoutAFolder_NeedsTheLibraryOfTheAlbums()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateGuestLibrary());
        await host.ScanAsync();

        var targets = host.GetService<IScanRunner>().GetTargets(new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [GetGuest(host).Id] });

        Assert.Contains(host.LibraryId, targets.LibraryIds);
    }

    [Fact]
    public async Task MetadataOnly_OfAnArtistWithoutAFolder_IncludesTheAlbums()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateGuestLibrary());
        await host.ScanAsync();
        var guest = GetGuest(host);

        var targets = host.GetService<IScanRunner>().GetTargets(new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [guest.Id] });

        // The other album is not one of the guest.
        Assert.Equal(new HashSet<Guid> { guest.Id, host.GetItem<MusicAlbum>("Artist/Album").Id }, targets.ItemIds.ToHashSet());
    }

    /// <summary>
    /// Two refreshes of the same items run one after the other.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task MetadataOnly_OfAnArtistWithoutAFolder_WaitsForARefreshOfTheAlbums()
    {
        var library = CreateGuestLibrary();
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        using var isBusy = new ManualResetEventSlim();
        using var canGoOn = new ManualResetEventSlim();
        library.SetMetadata(GuestTrack, i =>
        {
            ((Audio)i).AlbumArtists = ["Guest"];
            isBusy.Set();
            canGoOn.Wait(_timeout);
        });
        var options = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh };
        var refresh = new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [GetGuest(host).Id], RefreshOptions = options };

        var scanned = host.Scanner.QueueScan(new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [host.GetItem<MusicAlbum>("Artist/Album").Id], RefreshOptions = options });
        Assert.True(isBusy.Wait(_timeout, TestContext.Current.CancellationToken));
        var refreshed = host.Scanner.QueueScan(refresh);
        try
        {
            Assert.Null(host.Scanner.GetScans().Single(s => s.Request.CorrelationId.Equals(refresh.CorrelationId)).StartedUtc);
        }
        finally
        {
            canGoOn.Set();
        }

        Assert.All(await Task.WhenAll(scanned, refreshed).WaitAsync(_timeout, TestContext.Current.CancellationToken), r => Assert.Equal(ScanStatus.Completed, r.Status));
        Assert.Empty(host.Errors);
    }

    [Fact]
    public async Task MetadataOnly_WritesTheMetadataFiles()
    {
        const string Movie = "A (2000)/A (2000).mkv";
        var saver = new Mock<IMetadataSaver>();
        saver.Setup(s => s.Name).Returns("Saver");
        saver.Setup(s => s.IsEnabledFor(It.IsAny<BaseItem>(), It.IsAny<ItemUpdateType>())).Returns(true);
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Movie), s => s.AddSingleton(saver.Object));
        await host.ScanAsync();
        saver.Invocations.Clear();

        await host.ScanAsync(new ScanRequest
        {
            Mode = ScanMode.EnrichMetadata,
            ItemIds = [host.GetItem<Movie>(Movie).Id],
            RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllMetadata = true }
        });

        saver.Verify(s => s.SaveAsync(It.Is<BaseItem>(i => i.Path == host.GetPath(Movie)), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task MetadataOnly_OfAPerson_NeedsNoLibrary()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateShows());
        var person = new Person { Id = Guid.NewGuid(), Name = "Actor", Path = Person.GetPath("Actor"), DateCreated = DateTime.UtcNow, DateModified = DateTime.UtcNow };
        host.Save(person);

        await host.ScanAsync(new ScanRequest
        {
            Mode = ScanMode.EnrichMetadata,
            ItemIds = [person.Id, Guid.NewGuid()],
            RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh }
        });

        var result = Assert.Single(host.Plans.Results);
        Assert.Equal([person.Id], result.Updated);
        Assert.Empty(Assert.Single(result.Plan.Operations).LibraryIds);
        Assert.NotEqual(default, host.GetItems().OfType<Person>().Single().DateLastRefreshed);
    }

    [Fact]
    public async Task ImagesOnly_LeavesTheMetadata()
    {
        const string Movie = "A (2000)/A (2000).mkv";
        var library = new FixtureLibrary("Movies", CollectionType.movies, Movie);
        library.SetMetadata(Movie, i => i.Overview = "Old");
        await using var host = await PersistenceHost.CreateAsync(library, AddLocalImages);
        await host.ScanAsync();
        library.SetMetadata(Movie, i => i.Overview = "New");
        host.AddFile("A (2000)/poster.jpg");

        await host.ScanAsync(new ScanRequest
        {
            Mode = ScanMode.EnrichImages,
            ItemIds = [host.GetItem<Movie>(Movie).Id],
            RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ImageRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllMetadata = true }
        });

        var movie = host.GetItem<Movie>(Movie);
        Assert.Equal("Old", movie.Overview);
        Assert.Equal(host.GetPath("A (2000)/poster.jpg"), movie.GetImagePath(ImageType.Primary, 0));
        Assert.True(host.LastScan!.ImagesChanged);
    }

    [Fact]
    public async Task EditedMetadataFile_IsReadAgainOnce()
    {
        var library = CreateShows();
        var seen = CountMetadataReads(library, E1, E2, Other, "Show", "Other");
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();

        seen.Clear();
        Touch(host, "Show/Season 1/Show S01E01.nfo");
        await host.ScanAsync();
        Assert.Equal([E1], seen);
        await host.ScanAsync();
        Assert.Equal([E1], seen);

        // The file of a series is not next to a media file.
        library.SetMetadata("Show", i => i.Name = "New Name");
        Touch(host, "Show/tvshow.nfo");
        await host.ScanAsync();
        Assert.Equal("New Name", host.GetItem<Series>("Show").Name);
        Assert.Equal("New Name", host.GetItem<Season>("Show/Season 1").SeriesName);
        Assert.Equal(["New Name", "New Name"], new[] { E1, E2 }.Select(e => host.GetItem<Episode>(e).SeriesName));
        Assert.True((await host.ScanAsync())[0].Plan.IsEmpty);
    }

    [Fact]
    public async Task MetadataFileWithoutAnythingNew_IsReadOnce()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateShows());
        await host.ScanAsync();
        Touch(host, "Show/Season 1/Show S01E01.nfo");
        var identified = 0;
        host.Scanner.ProgressChanged += (_, e) => identified = e.Progress.Identified;

        Assert.True((await host.ScanAsync())[0].Plan.IsEmpty);
        Assert.Equal(1, identified);
        Assert.True((await host.ScanAsync())[0].Plan.IsEmpty);
        Assert.Equal(0, identified);
    }

    [Fact]
    public async Task NewAndDeletedImages_AreNoticed()
    {
        const string Movie = "A (2000)/A (2000).mkv";
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Movie + "\nB (2000)/B (2000).mkv"), AddLocalImages);
        await host.ScanAsync();

        Touch(host, "A (2000)/poster.jpg");
        await host.ScanAsync();
        var movie = host.GetItem<Movie>(Movie);
        Assert.True(movie.HasImage(ImageType.Primary));
        Assert.Equal([movie.Id], host.Plans.Results[0].Updated);
        Assert.True((await host.ScanAsync())[0].Plan.IsEmpty);

        host.Remove("A (2000)/poster.jpg");
        await host.ScanAsync();
        Assert.False(host.GetItem<Movie>(Movie).HasImage(ImageType.Primary));
        Assert.True((await host.ScanAsync())[0].Plan.IsEmpty);
    }

    [Fact]
    public async Task SeriesImages_AreNoticedByAPathScan()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateShows(), AddLocalImages);
        await host.ScanAsync();
        Touch(host, "Show/poster.jpg");
        Touch(host, "Show/season01-poster.jpg");
        Touch(host, "Other/poster.jpg");

        await ScanPathsAsync(host, "Show/poster.jpg");
        Assert.True(host.GetItem<Series>("Show").HasImage(ImageType.Primary));
        Assert.True(host.GetItem<Season>("Show/Season 1").HasImage(ImageType.Primary));
        Assert.False(host.GetItem<Series>("Other").HasImage(ImageType.Primary));

        host.Remove("Show/poster.jpg");
        await host.ScanAsync();
        Assert.False(host.GetItem<Series>("Show").HasImage(ImageType.Primary));
        Assert.True(host.GetItem<Season>("Show/Season 1").HasImage(ImageType.Primary));
        Assert.True(host.GetItem<Series>("Other").HasImage(ImageType.Primary));
    }

    // The folder of the series is listed before those of its seasons.
    [Fact]
    public async Task SeriesImageThatArrivesDuringAScan_IsNoticedByTheNext()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateShows(), AddLocalImages);
        await host.ScanAsync();

        host.FileSystem.Listing = path =>
        {
            if (path == host.GetPath("Show/Season 1"))
            {
                host.FileSystem.Listing = null;
                Touch(host, "Show/poster.jpg");
            }
        };
        await host.ScanAsync();
        Assert.Null(host.FileSystem.Listing);

        await host.ScanAsync();
        Assert.True(host.GetItem<Series>("Show").HasImage(ImageType.Primary));
        Assert.True((await host.ScanAsync())[0].Plan.IsEmpty);
    }

    [Fact]
    public async Task OldMetadata_IsRefreshedAfterTheIntervalOfTheLibrary()
    {
        var library = CreateShows();
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        var items = new[] { E1, E2 }.Select(BaseItem (e) => host.GetItem<Episode>(e)).Append(host.GetItem<Series>("Show")).ToArray();
        Array.ForEach(items, i => i.DateLastRefreshed = DateTime.UtcNow.AddDays(-40));
        host.Save(items);
        Assert.True((await host.ScanAsync())[0].Plan.IsEmpty);

        host.LibraryManager.GetLibraryOptions(host.LibraryManager.GetItemById(host.LibraryId)!).AutomaticRefreshIntervalDays = 30;
        await host.ScanAsync();
        Assert.Equal(items.Select(i => i.Id).Order(), host.Plans.Results[0].Updated.Order());
        Assert.True((await host.ScanAsync())[0].Plan.IsEmpty);
    }

    private static FixtureLibrary CreateShows() => new("Shows", CollectionType.tvshows, string.Join('\n', E1, E2, Other));

    private static void AddLocalImages(IServiceCollection services) => services.AddSingleton<IImageProvider>(p =>
    {
        // The real one checks whether the folder is on the disk.
        var fileSystem = p.GetRequiredService<MediaBrowser.Model.IO.IFileSystem>();
        return new FakeLocalImageProvider(item => new[] { System.IO.Path.Join(item.ContainingFolderPath, "poster.jpg"), System.IO.Path.Join(System.IO.Path.GetDirectoryName(item.Path), $"season{item.IndexNumber:00}-poster.jpg") }
            .Where(path => item is Movie or Series or Season && fileSystem.FileExists(path))
            .Select(path => new LocalImageInfo { FileInfo = fileSystem.GetFileInfo(path), Type = ImageType.Primary }));
    });

    private static ConcurrentQueue<string> CountMetadataReads(FixtureLibrary library, params string[] paths)
    {
        var seen = new ConcurrentQueue<string>();
        foreach (var path in paths)
        {
            library.SetMetadata(path, _ => seen.Enqueue(path));
        }

        return seen;
    }

    private static void Touch(PersistenceHost host, string path) => host.FileSystem.AddFile(host.GetPath(path), 1, DateTime.UtcNow);

    private static Task ScanPathsAsync(PersistenceHost host, params string[] paths)
        => host.ScanAsync(new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = paths.Select(p => System.IO.Path.GetFullPath(host.GetPath(p))).ToList() });

    private static List<string> GetEpisodes(PersistenceHost host) => host.GetItems().OfType<Episode>().Select(e => GetRelativePath(host, e)).Order(StringComparer.Ordinal).ToList();

    private static List<string> GetPaths(PersistenceHost host) => host.GetItems().Select(e => GetRelativePath(host, e)).Order(StringComparer.Ordinal).ToList();

    private static string GetRelativePath(PersistenceHost host, BaseItem item) => item.Path[(host.GetPath("x").Length - 1)..].Replace('\\', '/');

    /// <summary>
    /// Creates a library with an album of an artist that has no folder.
    /// </summary>
    private static FixtureLibrary CreateGuestLibrary()
    {
        var library = new FixtureLibrary("Music", CollectionType.music, GuestTrack + "\nArtist/Other/01 - Other.mp3");
        library.SetMetadata("Artist/Album", i => ((MusicAlbum)i).AlbumArtists = ["Guest"]);
        library.SetMetadata(GuestTrack, i => ((Audio)i).AlbumArtists = ["Guest"]);
        return library;
    }

    private static MusicArtist GetGuest(PersistenceHost host) => host.GetItems().OfType<MusicArtist>().Single(a => a.Name == "Guest");
}
