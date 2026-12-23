using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Enrichment;
using Jellyfin.Scanner.Interception;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Enrichment;

[Collection(ServerHostTests.Name)]
public class EnrichmentTests
{
    [Fact]
    public async Task Enrich_PeopleGenresStudios_AreReturnedNotWritten()
    {
        using var host = new EnrichmentHost([new FakeLocalProvider<Movie>("Local", _ => SampleMetadata.CreateResult<Movie>(1))]);

        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv")));

        Assert.Equal(["Shared Actor", "Actor 1"], result.People.Select(p => p.Name));
        Assert.NotEmpty(result.Item.Genres);
        Assert.NotEmpty(result.Item.Studios);
    }

    [Fact]
    public async Task Enrich_KnownFile_StartsFromStoredItem()
    {
        using var host = new EnrichmentHost();
        var stored = host.CreateItem<Movie>("Movie/Movie.mkv", m =>
        {
            (m.Name, m.Overview) = ("Edited by the user", "Stored");
            m.LockedFields = [MetadataField.Name];
            m.DateLastRefreshed = DateTime.UtcNow;
            m.DateModified = InMemoryFileSystem.Timestamp;
        });
        stored.PresentationUniqueKey = stored.CreatePresentationUniqueKey();
        host.Library.Items.Add(stored);

        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv"), FileChangeKind.Unchanged));

        Assert.Equal(("Edited by the user", "Stored"), (result.Item.Name, result.Item.Overview));
        Assert.Equal([MetadataField.Name], result.Item.LockedFields);
        Assert.False(result.MetadataChanged);

        // The rest of the server works with the instance in the library at the same time.
        Assert.NotSame(stored, result.Item);
    }

    [Fact]
    public async Task Enrich_KnownFileMoved_PathAndParentAreUpdated()
    {
        using var host = new EnrichmentHost();
        var stored = host.CreateItem<Movie>("Old/Movie.mkv", m => (m.Overview, m.DateLastRefreshed) = ("Stored", DateTime.UtcNow));
        host.Library.Items.Add(stored);
        var folder = host.CreateItem<Folder>("New");
        var found = host.CreateItem<Movie>("New/Movie.mkv", m => m.Id = stored.Id);

        var result = await host.EnrichAsync(EnrichmentHost.Identify(found, FileChangeKind.Unchanged, folder));

        Assert.Equal((found.Path, folder.Id, "Stored"), (result.Item.Path, result.Item.ParentId, result.Item.Overview));
        Assert.True(result.MetadataChanged);
    }

    [Fact]
    public async Task Enrich_KnownFileIsSomethingElseNow_StartsNew()
    {
        using var host = new EnrichmentHost();
        var found = host.CreateItem<Movie>("Movie/Movie.mkv");
        host.Library.Items.Add(new Episode { Id = found.Id, Path = found.Path, Name = "An episode", Overview = "Stored" });

        var result = await host.EnrichAsync(EnrichmentHost.Identify(found, FileChangeKind.Unchanged));

        Assert.IsType<Movie>(result.Item);
        Assert.Null(result.Item.Overview);
        Assert.True(result.MetadataChanged);
    }

    [Fact]
    public async Task Enrich_KnownFileIsMoreSpecificNow_StartsNew()
    {
        using var host = new EnrichmentHost();
        var found = host.CreateItem<Video>("Videos/Video.mkv");
        host.Library.Items.Add(new Movie { Id = found.Id, Path = found.Path, Name = "A movie" });

        var result = await host.EnrichAsync(EnrichmentHost.Identify(found, FileChangeKind.Unchanged));

        Assert.Equal((typeof(Video), "Video"), (result.Item.GetType(), result.Item.Name));
    }

    [Fact]
    public async Task Enrich_KnownEpisodeMovedToNewSeries_BelongsToThat()
    {
        using var host = new EnrichmentHost();
        var stored = host.CreateItem<Episode>("Old/Season 1/Old S01E01.mkv", e => (e.SeriesId, e.SeasonId, e.SeriesName) = (Guid.NewGuid(), Guid.NewGuid(), "Old"));
        host.Library.Items.Add(stored);
        var series = host.CreateItem<Series>("New");
        var season = host.CreateItem<Season>("New/Season 2", s => s.IndexNumber = 2);
        var found = host.CreateItem<Episode>("New/Season 2/New S02E01.mkv", e => (e.Id, e.SeriesId, e.SeasonId) = (stored.Id, series.Id, season.Id));
        EnrichmentHost.Identify(season, FileChangeKind.New, series);

        var result = await host.EnrichAsync(EnrichmentHost.Identify(found, FileChangeKind.Unchanged, season, series));

        var episode = Assert.IsType<Episode>(result.Item);
        Assert.Equal((series.Id, season.Id), (episode.SeriesId, episode.SeasonId));
        Assert.Equal(("New", season.Name), (episode.SeriesName, episode.SeasonName));
    }

    [Fact]
    public async Task Enrich_SeasonHadOnlyMissingEpisodes_IsNoLongerVirtual()
    {
        using var host = new EnrichmentHost();
        var series = host.CreateItem<Series>("Show");
        var season = host.CreateItem<Season>("Show/Season 1", s => (s.IndexNumber, s.IsVirtualItem) = (1, true));

        var result = await host.EnrichAsync(EnrichmentHost.Identify(season, FileChangeKind.New, series));

        Assert.False(result.Item.IsVirtualItem);
        Assert.True(result.MetadataChanged);
    }

    [Fact]
    public async Task Enrich_SongIds_TagsWinOverOnlineProvider()
    {
        const string TagId = "52709206-8816-3c12-9ff6-f957f2f1eecf";
        const string OtherId = "b1392450-e666-3926-a536-22c65f834433";
        using var host = new EnrichmentHost(
        [
            new FakeLocalProvider<Audio>("Tags", _ => CreateSong((MetadataProvider.MusicBrainzAlbum, TagId))),
            new FakeRemoteProvider<Audio, SongInfo>("Online", _ => CreateSong((MetadataProvider.MusicBrainzAlbum, OtherId), (MetadataProvider.MusicBrainzReleaseGroup, OtherId)))
        ]);

        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Audio>("Band/Album/Song.mp3")));

        Assert.Equal(TagId, result.Item.GetProviderId(MetadataProvider.MusicBrainzAlbum));
        Assert.Equal(OtherId, result.Item.GetProviderId(MetadataProvider.MusicBrainzReleaseGroup));

        static MetadataResult<Audio> CreateSong(params (MetadataProvider Provider, string Id)[] ids)
        {
            var song = new Audio();
            Array.ForEach(ids, i => song.SetProviderId(i.Provider, i.Id));
            return new MetadataResult<Audio> { HasMetadata = true, Item = song };
        }
    }

    /// <summary>
    /// Stage 1 only compares the media file.
    /// </summary>
    /// <param name="isNfoChanged">Whether the NFO file changed.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Enrich_UnchangedFile_ReadsChangedNfo(bool isNfoChanged)
    {
        var nfo = new FakeLocalProvider<Movie>("Nfo", _ => new MetadataResult<Movie> { HasMetadata = true, Item = new Movie { Overview = "New" } }) { IsChanged = isNfoChanged };
        var online = new FakeRemoteProvider<Movie, MovieInfo>("Online", _ => null);
        using var host = new EnrichmentHost([nfo, online]);
        host.Library.Items.Add(host.CreateItem<Movie>("Movie/Movie.mkv", m =>
        {
            (m.Overview, m.DateLastRefreshed, m.DateModified) = ("Old", DateTime.UtcNow, InMemoryFileSystem.Timestamp);
            m.PresentationUniqueKey = m.CreatePresentationUniqueKey();
        }));

        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv"), FileChangeKind.Unchanged));

        Assert.Equal(isNfoChanged ? "New" : "Old", result.Item.Overview);
        Assert.Equal(isNfoChanged, result.MetadataChanged);
        Assert.Equal(isNfoChanged ? 1 : 0, nfo.Calls);
        Assert.Empty(online.Lookups);
    }

    [Fact]
    public async Task Enrich_FileModified_IsReported()
    {
        using var host = new EnrichmentHost();
        host.Library.Items.Add(host.CreateItem<Movie>("Movie/Movie.mkv", m => (m.DateLastRefreshed, m.DateModified) = (DateTime.UtcNow, new(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc))));

        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv"), FileChangeKind.Changed));

        Assert.True(result.WasFileModified);
        Assert.Equal((InMemoryFileSystem.Timestamp, 1024L), (result.Item.DateModified, result.Item.Size));
    }

    [Fact]
    public async Task Enrich_Unidentified_StoredWithBasicDataOnly()
    {
        var online = new FakeRemoteProvider<Movie, MovieInfo>("Online", _ => SampleMetadata.CreateResult<Movie>(1));
        var images = new FakeRemoteImageProvider(ImageType.Primary);
        using var host = new EnrichmentHost([online, images]);
        var identified = EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv"));
        var identification = identified.Identification! with
        {
            Candidates = [new() { Kind = MediaKind.Movie, Confidence = 0.5 }, new() { Kind = MediaKind.Episode, Confidence = 0.4 }]
        };

        var result = await host.EnrichAsync(identified with { Identification = identification });

        Assert.True(result.IsUnidentified);
        Assert.Equal("Movie", result.Item.Name);
        Assert.True(result.MetadataChanged);
        Assert.Empty(online.Lookups);
        Assert.Equal(0, images.Calls);

        // The next scan has to look at it again.
        Assert.Equal(default, result.Item.DateLastRefreshed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Enrich_ProviderFails_OthersRunAndItemIsTriedAgain(bool isFailing)
    {
        var broken = new FakeRemoteProvider<Movie, MovieInfo>("Broken", _ => isFailing ? throw new InvalidOperationException("The service is down.") : null);
        var working = new FakeRemoteProvider<Movie, MovieInfo>("Working", _ => new MetadataResult<Movie> { HasMetadata = true, Item = new Movie { Overview = "Found" } });
        using var host = new EnrichmentHost([broken, working]);

        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv")));

        Assert.Equal("Found", result.Item.Overview);
        Assert.Equal(isFailing, result.Item.DateLastRefreshed == default);
    }

    [Theory]
    [InlineData(FileChangeKind.New)]
    [InlineData(FileChangeKind.Unchanged)]
    public async Task Run_EnricherFails_KeepsWhatThereIs(FileChangeKind change)
    {
        var item = EnrichmentHost.Identify(new Movie { Id = Guid.NewGuid(), Name = "Movie", Path = EnrichmentHost.GetPath("Movie.mkv") }, change);
        using var host = new EnrichmentHost();
        var runner = new EnrichmentRunner([CreateEnricher(new InvalidOperationException())], host.GetService<InterceptorChain<IEnrichmentInterceptor>>(), host.Library.Object, host.GetService<ExtraOwners>(), NullLogger<EnrichmentRunner>.Instance);

        var result = await runner.EnrichAsync(item, host.CreateContext(), host.CreateOptions(), CancellationToken.None);

        if (change == FileChangeKind.New)
        {
            Assert.Same(item.Item, result!.Item);
            Assert.True(result.MetadataChanged);
        }
        else
        {
            Assert.Null(result);
        }
    }

    [Fact]
    public async Task Run_Cancelled_Throws()
    {
        var item = EnrichmentHost.Identify(new Movie { Path = EnrichmentHost.GetPath("Movie.mkv") });
        using var host = new EnrichmentHost();
        var runner = new EnrichmentRunner([CreateEnricher(new OperationCanceledException())], host.GetService<InterceptorChain<IEnrichmentInterceptor>>(), host.Library.Object, host.GetService<ExtraOwners>(), NullLogger<EnrichmentRunner>.Instance);

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await runner.EnrichAsync(item, host.CreateContext(), host.CreateOptions(), new CancellationToken(true)));
    }

    [Fact]
    public async Task Enrich_NewAlbum_TakesMetadataFromSongs()
    {
        const string ReleaseGroupId = "11111111-2222-3333-4444-555555555555";
        using var host = new EnrichmentHost();
        var songs = new[] { CreateSong(1, "Guest"), CreateSong(2, "Band"), CreateSong(3, "Band") };
        var album = host.CreateItem<MusicAlbum>("Band/Folder");

        var result = await host.EnrichAsync(EnrichmentHost.Identify(album), context: await EnrichChildrenAsync(host, album, songs));

        Assert.Equal("The Album", result.Item.Name);
        Assert.Equal(["Band | AlbumArtist | ", "Band | Artist | ", "Guest | Artist | "], SampleMetadata.Describe(result.People));
        var found = Assert.IsType<MusicAlbum>(result.Item);
        Assert.Equal(["Band"], found.AlbumArtists);
        Assert.Equal(["Band", "Guest"], found.Artists.Order());
        Assert.Equal(["Genre 1", "Genre 2", "Genre 3", "Rock"], found.Genres.Order());
        Assert.Equal(["Label"], found.Studios);
        Assert.Equal((1991, new DateTime(1991, 1, 1, 0, 0, 0, DateTimeKind.Utc)), (found.ProductionYear, found.PremiereDate));
        Assert.Equal(ReleaseGroupId, result.Item.GetProviderId(MetadataProvider.MusicBrainzReleaseGroup));
        Assert.Equal(3 * TimeSpan.TicksPerMinute, result.Item.RunTimeTicks);

        Audio CreateSong(int number, string artist) => host.CreateItem<Audio>($"Band/Folder/{number}.mp3", s =>
        {
            (s.Album, s.Artists, s.AlbumArtists) = ("The Album", [artist], ["Band"]);
            (s.Genres, s.Studios, s.ProductionYear) = (["Genre " + number, "Rock"], ["Label"], 1990 + number);
            (s.RunTimeTicks, s.PremiereDate) = (TimeSpan.TicksPerMinute, new DateTime(1990 + number, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            s.SetProviderId(MetadataProvider.MusicBrainzReleaseGroup, ReleaseGroupId);
        });
    }

    [Fact]
    public async Task Enrich_KnownAlbum_CombinesStoredAndNewSongs()
    {
        using var host = new EnrichmentHost();
        var storedSong = host.CreateItem<Audio>("Band/Album/1.mp3", s => (s.Artists, s.RunTimeTicks) = (["Old"], TimeSpan.TicksPerMinute));
        var changedSong = host.CreateItem<Audio>("Band/Album/2.mp3", s => (s.Artists, s.RunTimeTicks) = (["Before"], TimeSpan.TicksPerMinute));
        var album = host.CreateItem<MusicAlbum>("Band/Album", a => (a.DateLastRefreshed, a.Children) = (DateTime.UtcNow, [storedSong, changedSong]));
        var context = await EnrichChildrenAsync(
            host,
            album,
            host.CreateItem<Audio>("Band/Album/2.mp3", s => (s.Artists, s.RunTimeTicks) = (["After"], TimeSpan.TicksPerMinute)),
            host.CreateItem<Audio>("Band/Album/3.mp3", s => (s.Artists, s.RunTimeTicks) = (["New"], TimeSpan.TicksPerMinute)));

        var result = await host.EnrichAsync(EnrichmentHost.Identify(album, FileChangeKind.Unchanged), context: context);

        Assert.Equal(["Old", "After", "New"], Assert.IsType<MusicAlbum>(result.Item).Artists);
        Assert.Equal(3 * TimeSpan.TicksPerMinute, result.Item.RunTimeTicks);
        Assert.Equal(3, ((Folder)result.Item).Children.Count());
    }

    /// <summary>
    /// Dynamic image providers, such as the one that takes the cover of an album from its songs, find the songs of this scan.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Enrich_NewAlbum_ImageProviderSeesSongs()
    {
        IReadOnlyList<string>? seen = null;
        var provider = new Mock<IDynamicImageProvider>();
        provider.Setup(p => p.Supports(It.IsAny<BaseItem>())).Returns((BaseItem i) => i is MusicAlbum);
        provider.Setup(p => p.Name).Returns("Cover");
        provider.Setup(p => p.GetSupportedImages(It.IsAny<BaseItem>())).Returns([ImageType.Primary]);
        provider.Setup(p => p.GetImage(It.IsAny<BaseItem>(), It.IsAny<ImageType>(), It.IsAny<CancellationToken>()))
            .Callback((BaseItem i, ImageType _, CancellationToken _) => seen = ((Folder)i).Children.Select(c => c.Name).ToList())
            .ReturnsAsync(new DynamicImageResponse());
        using var host = new EnrichmentHost([provider.Object]);

        var album = host.CreateItem<MusicAlbum>("Band/Album");
        await host.EnrichAsync(EnrichmentHost.Identify(album), context: await EnrichChildrenAsync(host, album, host.CreateItem<Audio>("Band/Album/Song.mp3")));

        Assert.Equal(["Song"], seen);
    }

    [Fact]
    public async Task Enrich_NewArtist_TakesGenresFromSongs()
    {
        using var host = new EnrichmentHost();
        var artist = host.CreateItem<MusicArtist>("Band");
        var song = host.CreateItem<Audio>("Band/Song.mp3", s => s.Genres = ["Rock"]);

        // Without a parent, it would be an artist that only exists because songs name it.
        var identified = EnrichmentHost.Identify(artist, FileChangeKind.New, host.CreateItem<Folder>("Rock"));
        var result = await host.EnrichAsync(identified, context: await EnrichChildrenAsync(host, artist, song));

        Assert.Equal(["Rock"], result.Item.Genres);
    }

    [Fact]
    public async Task Enrich_NewSeason_TakesDateFromEpisodes()
    {
        using var host = new EnrichmentHost();
        var series = host.CreateItem<Series>("Show");
        var season = host.CreateItem<Season>("Show/Season 1", s => s.IndexNumber = 1);
        var date = new DateTime(2001, 2, 3, 0, 0, 0, DateTimeKind.Utc);
        var context = await EnrichChildrenAsync(
            host,
            season,
            host.CreateItem<Episode>("Show/Season 1/Show S01E01.mkv", e => e.PremiereDate = date),
            host.CreateItem<Episode>("Show/Season 1/Show S01E02.mkv", e => e.PremiereDate = date.AddDays(7)));

        var result = await host.EnrichAsync(EnrichmentHost.Identify(season, FileChangeKind.New, series), context: context);

        Assert.Equal((date, 2001), (result.Item.PremiereDate, result.Item.ProductionYear));
        Assert.Equal("Show", Assert.IsType<Season>(result.Item).SeriesName);
    }

    [Fact]
    public async Task Enrich_Specials_AreNamedAsConfigured()
    {
        using var host = new EnrichmentHost();
        host.LibraryOptions.SeasonZeroDisplayName = "Extras";
        var series = host.CreateItem<Series>("Show");
        var season = host.CreateItem<Season>("Show/Specials", s => s.IndexNumber = 0);
        var lockedSeason = host.CreateItem<Season>("Show/Season 0", s => (s.IndexNumber, s.LockedFields) = (0, [MetadataField.Name]));

        Assert.Equal("Extras", (await host.EnrichAsync(EnrichmentHost.Identify(season, FileChangeKind.New, series))).Item.Name);
        Assert.Equal("Season 0", (await host.EnrichAsync(EnrichmentHost.Identify(lockedSeason, FileChangeKind.New, series))).Item.Name);
    }

    [Theory]
    [InlineData(2, 5, 5)]
    [InlineData(5, 2, null)]
    [InlineData(null, 2, null)]
    public async Task Enrich_EpisodeRange_MustBeValid(int? start, int? end, int? expectedEnd)
    {
        var nfo = new FakeLocalProvider<Episode>("Nfo", _ => new MetadataResult<Episode> { HasMetadata = true, Item = new Episode { IndexNumber = start, IndexNumberEnd = end } });
        using var host = new EnrichmentHost([nfo]);

        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Episode>("Show/Episode.mkv")));

        Assert.Equal((start, expectedEnd), (result.Item.IndexNumber, Assert.IsType<Episode>(result.Item).IndexNumberEnd));
    }

    [Fact]
    public async Task Enrich_OldItem_IsRefreshedAfterInterval()
    {
        var online = new FakeRemoteProvider<Movie, MovieInfo>("Online", _ => null);
        using var host = new EnrichmentHost([online]);
        host.LibraryOptions.AutomaticRefreshIntervalDays = 30;
        var movie = host.CreateItem<Movie>("Movie/Movie.mkv", m => m.DateLastRefreshed = DateTime.UtcNow.AddDays(-29));
        host.Library.Items.Add(movie);

        await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv"), FileChangeKind.Unchanged));
        Assert.Empty(online.Lookups);

        movie.DateLastRefreshed = DateTime.UtcNow.AddDays(-31);
        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv"), FileChangeKind.Unchanged));
        Assert.Single(online.Lookups);
        Assert.True(result.Item.DateLastRefreshed > DateTime.UtcNow.AddDays(-1));
    }

    /// <summary>
    /// Every type that Stage 2.5 creates has exactly one enricher.
    /// </summary>
    /// <param name="type">The type.</param>
    [Theory]
    [InlineData(typeof(Movie))]
    [InlineData(typeof(Trailer))]
    [InlineData(typeof(Video))]
    [InlineData(typeof(MusicVideo))]
    [InlineData(typeof(Series))]
    [InlineData(typeof(Season))]
    [InlineData(typeof(Episode))]
    [InlineData(typeof(MusicArtist))]
    [InlineData(typeof(MusicAlbum))]
    [InlineData(typeof(Audio))]
    [InlineData(typeof(Book))]
    [InlineData(typeof(AudioBook))]
    [InlineData(typeof(Photo))]
    [InlineData(typeof(PhotoAlbum))]
    [InlineData(typeof(Folder))]
    [InlineData(typeof(BoxSet))]
    [InlineData(typeof(MediaBrowser.Controller.Playlists.Playlist))]
    [InlineData(typeof(Person))]
    [InlineData(typeof(Genre))]
    [InlineData(typeof(MusicGenre))]
    [InlineData(typeof(Studio))]
    [InlineData(typeof(Year))]
    public void CanEnrich_EveryType_OneEnricher(Type type)
    {
        using var host = new EnrichmentHost();
        var item = new IdentifiedItem { Item = (BaseItem)Activator.CreateInstance(type)! };

        Assert.Single(host.GetService<IEnumerable<IMetadataEnricher>>(), e => e.CanEnrich(item));
    }

    private static IMetadataEnricher CreateEnricher(Exception exception)
    {
        var enricher = new Mock<IMetadataEnricher>();
        enricher.Setup(e => e.CanEnrich(It.IsAny<IdentifiedItem>())).Returns(true);
        enricher.Setup(e => e.EnrichAsync(It.IsAny<IdentifiedItem>(), It.IsAny<ScanContext>(), It.IsAny<EnrichmentOptions>(), It.IsAny<CancellationToken>())).ThrowsAsync(exception);
        return enricher.Object;
    }

    private static async Task<ScanContext> EnrichChildrenAsync(EnrichmentHost host, BaseItem container, params BaseItem[] items)
    {
        var context = host.CreateContext();
        foreach (var item in items)
        {
            await host.EnrichAsync(EnrichmentHost.Identify(item, FileChangeKind.New, container), context: context);
        }

        return context;
    }
}
