using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Identification;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Scanner.Tests.Aggregation;

public class ContainerResolverTests
{
    public static TheoryData<CollectionType?, string, string, string, string> MetadataFiles => new()
    {
        { CollectionType.tvshows, "Show (2005) [tvdbid=7]/Season 1/Show S01E01.mkv", "tvshow.nfo", "<tvshow><title>Name</title><year>2006</year><tmdbid>5</tmdbid></tvshow>", "5" },
        { CollectionType.music, "Artist/Album/01.mp3", "Artist.NFO", "<artist><name>Name</name><musicbrainzartistid>00000005-0000-0000-0000-000000000000</musicbrainzartistid></artist>", "00000005-0000-0000-0000-000000000000" },
        { CollectionType.movies, "Bond [boxset]/Dr No (1962)/Dr No (1962).mkv", "collection.xml", "<Item><LocalTitle>Name</LocalTitle><TmdbId>5</TmdbId></Item>", "5" }
    };

    [Theory]
    [MemberData(nameof(MetadataFiles))]
    public async Task NewContainer_TakesIdentityFromMetadataFile(CollectionType? collectionType, string file, string metadataFile, string content, string providerId)
    {
        var folder = file.Split('/')[0];
        using var host = new IdentificationHost(collectionType, file, $"{folder}/{metadataFile}").WithText($"{folder}/{metadataFile}", content);
        var root = host.Context.Root.Path;

        await host.BuildAsync();

        var container = Assert.Single(host.Context.Scope.GetContainers(), c => c.Key.Path == host.GetFullPath(folder));
        Assert.True(container.IsNew);
        Assert.Null(container.ParentKey);
        Assert.Equal("Name", container.Item.Name);
        Assert.Equal("Name", container.Hints.Name);
        Assert.Contains(providerId, container.Item.ProviderIds.Values);
        Assert.Equal(InMemoryLibraryManager.GetId(container.Item.Path, container.Item.GetType()), container.Item.Id);
        Assert.Equal(InMemoryLibraryManager.GetId(root, typeof(Folder)), container.Item.ParentId);
    }

    [Fact]
    public async Task NewSeries_WithoutMetadataFile_TakesIdentityFromFolderName()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "Show (2005) [tvdbid=7]/Show S01E01.mkv");

        await host.BuildAsync();

        var series = GetContainer<Series>(host);
        Assert.Equal(("Show", 2005, "7"), (series.Name, series.ProductionYear, series.ProviderIds["Tvdb"]));
    }

    [Fact]
    public async Task InvalidProviderId_InMetadataFile_DoesNotReplaceTheOneOfTheFolder()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "Show [tmdbid=7]/Show S01E01.mkv", "Show [tmdbid=7]/tvshow.nfo")
            .WithText("Show [tmdbid=7]/tvshow.nfo", "<tvshow><title>Show</title><tmdbid>unknown</tmdbid></tvshow>");

        await host.BuildAsync();

        Assert.Equal("7", GetContainer<Series>(host).ProviderIds["Tmdb"]);
    }

    [Fact]
    public async Task InvalidProviderId_InFolderName_IsIgnored()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "Show [tmdbid=unknown]/Show S01E01.mkv");

        await host.BuildAsync();

        Assert.Empty(GetContainer<Series>(host).ProviderIds);
    }

    [Theory]
    [InlineData("Season 1", "Season 1", 1)]
    [InlineData("Specials", "Specials", 0)]
    [InlineData("Book One", "Book One", 3)]
    public async Task SeasonWithFolder_HasNumberAndReferenceToSeries(string folder, string name, int number)
    {
        using var host = new IdentificationHost(CollectionType.tvshows, $"Show/{folder}/01.mkv", $"Show/{folder}/season.nfo")
            .WithText($"Show/{folder}/season.nfo", "<season><seasonnumber>3</seasonnumber></season>");

        await host.BuildAsync();

        var series = GetContainer<Series>(host);
        var season = GetContainer<Season>(host);
        Assert.Equal((name, number), (season.Name, season.IndexNumber));
        Assert.Equal((series.Id, series.Id, "Show"), (season.ParentId, season.SeriesId, season.SeriesName));
    }

    [Fact]
    public async Task LooseEpisodes_GetSeriesAndSeasonWithoutFolder()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "The Office S02E01.mkv", "Various/Pilot.mkv");

        var item = (await host.BuildAsync())[0];

        var episode = Assert.IsType<Episode>(item.Item);
        var season = Assert.IsType<Season>(item.Containers[1].Item);
        Assert.Equal(("The Office", null), (item.Containers[0].Item.Name, item.Containers[0].Item.Path));
        Assert.Equal(("Season 2", 2, null), (season.Name, season.IndexNumber, season.Path));
        Assert.Equal((item.Containers[0].Item.Id, season.Id), (episode.SeriesId, episode.SeasonId));
        Assert.Equal(InMemoryLibraryManager.GetId(host.Context.Root.Path, typeof(Folder)), episode.ParentId);
    }

    [Fact]
    public async Task EpisodeWithoutNumber_BelongsToUnknownSeason()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "Show/Pilot.mkv");

        var item = Assert.Single(await host.BuildAsync());

        Assert.Equal(("NameSeasonUnknown", null), (item.Containers[1].Item.Name, item.Containers[1].Item.IndexNumber));
        Assert.Equal(item.Containers[0].Item.Id, item.Item.ParentId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Containers_DoNotDependOnWhichFileComesFirst(bool reverse)
    {
        using var host = new IdentificationHost(
            null,
            "Downloads/Show S01E03.mkv",
            "Downloads/Up (2009).mkv",
            "Show/tvshow.nfo",
            "Show/Season 1/season.nfo",
            "Show/Season 1/Show S01E01.mkv",
            "Show/Show S01E02.mkv")
            .WithText("Show/tvshow.nfo", "<tvshow><title>The Show</title></tvshow>")
            .WithText("Show/Season 1/season.nfo", "<season><title>The Beginning</title></season>");

        await host.BuildAsync(results => reverse ? results.Reverse() : results);

        Assert.Equal(
            ["Downloads in -", "The Beginning in Show", "The Show in -"],
            host.Context.Scope.GetContainers()
                .Select(c => $"{c.Item.Name} in {(c.ParentKey is null ? "-" : host.GetContainerPath(c.ParentKey))}")
                .Order(StringComparer.Ordinal));
        Assert.Equal(3, host.Context.Scope.GetItems(ContainerKey.FromPath(ContainerKind.Series, host.GetFullPath("Show"))).Count);
    }

    [Fact]
    public async Task ExistingContainers_AreFoundByPathAndKeepTheirValues()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv", "Show/Season 1/Show S01E02.mkv", "Show/tvshow.nfo")
            .WithText("Show/tvshow.nfo", "<tvshow><title>From NFO</title></tvshow>");
        var series = host.AddExisting<Series>("Show", "Edited by user", s => s.Overview = "Text");
        var season = host.AddExisting<Season>("Show/Season 1", "First");

        var items = await host.BuildAsync();

        Assert.All(items, i => Assert.Equal([series.Id, season.Id], i.Containers.Select(c => c.ExistingItemId!.Value)));
        var found = GetContainer<Series>(host);
        Assert.Equal(("Edited by user", "Text"), (found.Name, found.Overview));
        Assert.Equal("Edited by user", Assert.IsType<Episode>(items[0].Item).SeriesName);
        Assert.Equal(series.Id, GetContainer<Season>(host).ParentId);
        Assert.Equal("From NFO", host.Context.Scope.GetContainers().Single(c => c.Item is Series).Hints.Name);

        // One query for each container, however many files there are.
        Assert.Equal(2, host.Library.Queries.Count);
    }

    [Fact]
    public async Task ExistingItemOfOtherType_IsNotUsed()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "Show/Show S01E01.mkv");
        host.AddExisting<Folder>("Show", "Show");

        await host.BuildAsync();

        Assert.All(host.Context.Scope.GetContainers(), c => Assert.True(c.IsNew));
    }

    [Fact]
    public async Task RenamedSeries_KeepsItemAndSeasons()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "New Name [tvdbid=7]/Season 1/New S01E01.mkv");
        var series = host.AddExisting<Series>("Old Name", "Old Name", s => s.SetProviderId(MetadataProvider.Tvdb, "7"));
        var otherSeason = host.AddExisting<Season>("Old Name/Season 2", "Season 2", s => (s.ParentId, s.IndexNumber) = (series.Id, 2));
        var season = host.AddExisting<Season>("Old Name/Season 1", "Season 1", s => (s.ParentId, s.IndexNumber) = (series.Id, 1));

        var item = Assert.Single(await host.BuildAsync());

        Assert.Equal([series.Id, season.Id], item.Containers.Select(c => c.ExistingItemId!.Value));
        Assert.Equal(host.GetFullPath("New Name [tvdbid=7]"), item.Containers[0].Item.Path);
        Assert.Equal(host.GetFullPath("New Name [tvdbid=7]/Season 1"), item.Containers[1].Item.Path);
        Assert.Equal(host.GetFullPath("Old Name/Season 2"), otherSeason.Path);
    }

    [Fact]
    public async Task SameProviderId_InFolderThatStillExists_IsAnotherSeries()
    {
        using var host = new IdentificationHost(
            CollectionType.tvshows,
            "Show [tvdbid=7]/Show S01E01.mkv",
            "Show 4K [tvdbid=7]/Show S01E01.mkv");
        var series = host.AddExisting<Series>("Show [tvdbid=7]", "Show", s => s.SetProviderId(MetadataProvider.Tvdb, "7"));

        await host.BuildAsync();

        var containers = host.Context.Scope.GetContainers().Where(c => c.Item is Series).ToDictionary(c => c.Key.Name);
        Assert.Equal(series.Id, containers["Show [tvdbid=7]"].ExistingItemId);
        Assert.True(containers["Show 4K [tvdbid=7]"].IsNew);
    }

    [Fact]
    public async Task VanishedSeries_IsTakenOverOnlyOnce()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "A [tvdbid=7]/A S01E01.mkv", "B [tvdbid=7]/B S01E01.mkv");
        var series = host.AddExisting<Series>("Old", "Old", s => s.SetProviderId(MetadataProvider.Tvdb, "7"));

        await host.BuildAsync();

        Assert.Equal([null, series.Id], host.Context.Scope.GetContainers().Where(c => c.Item is Series).Select(c => c.ExistingItemId).Order());
        var searches = host.Library.Queries.Where(q => q.HasAnyProviderId is not null).ToList();
        Assert.Equal(2, searches.Count);
        Assert.All(searches, q => Assert.Equal((host.Context.Root.LibraryId, true), (q.ParentId, q.Recursive)));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task VanishedSeries_OnOfflineDrive_IsNotTakenOver(bool isOffline, bool isTakenOver)
    {
        var otherRoot = Path.Combine(FixtureLibrary.MemoryRoot, "media", "Other");
        using var host = new IdentificationHost(CollectionType.tvshows, "Show [tvdbid=7]/Show S01E01.mkv");
        host.Context.LibraryOptions.PathInfos = [.. host.Context.LibraryOptions.PathInfos, new(otherRoot)];
        if (!isOffline)
        {
            host.FileSystem.AddFile(Path.Combine(otherRoot, "Something else.mkv"));
        }

        host.AddExisting<Series>(Path.Combine(otherRoot, "Show"), "Show", s => s.SetProviderId(MetadataProvider.Tvdb, "7"));

        await host.BuildAsync();

        Assert.Equal(isTakenOver, !host.Context.Scope.GetContainers().Single(c => c.Item is Series).IsNew);
    }

    [Fact]
    public async Task ArtistIdOfAlbum_DoesNotIdentifyIt()
    {
        using var host = new IdentificationHost(CollectionType.music, "Artist/New/01.mp3", "Artist/New/album.nfo", "Artist/Moved/01.mp3", "Artist/Moved/album.nfo")
            .WithText("Artist/New/album.nfo", "<album><musicbrainzalbumartistid>00000001-0000-0000-0000-000000000000</musicbrainzalbumartistid><musicbrainzalbumid>00000002-0000-0000-0000-000000000000</musicbrainzalbumid></album>")
            .WithText("Artist/Moved/album.nfo", "<album><musicbrainzalbumartistid>00000001-0000-0000-0000-000000000000</musicbrainzalbumartistid><musicbrainzalbumid>00000003-0000-0000-0000-000000000000</musicbrainzalbumid></album>");
        var album = host.AddExisting<MusicAlbum>("Artist/Old", "Old", a =>
        {
            a.SetProviderId(MetadataProvider.MusicBrainzAlbumArtist, "00000001-0000-0000-0000-000000000000");
            a.SetProviderId(MetadataProvider.MusicBrainzAlbum, "00000003-0000-0000-0000-000000000000");
        });

        await host.BuildAsync(results => results.Reverse());

        var containers = host.Context.Scope.GetContainers().ToDictionary(c => c.Key.Name);
        Assert.True(containers["New"].IsNew);
        Assert.Equal(album.Id, containers["Moved"].ExistingItemId);
    }

    [Fact]
    public async Task ContainersWithoutFolder_AreFoundAgain()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "Show S01E01.mkv", "Show S02E01.mkv", "Show Pilot/Pilot.mkv");
        var series = host.AddExisting<Series>(null, "Show");
        var first = host.AddExisting<Season>(null, "Season 1", s => (s.ParentId, s.IndexNumber) = (series.Id, 1));
        host.AddExisting<Season>(null, "Season 1", s => (s.ParentId, s.IndexNumber) = (Guid.NewGuid(), 1));

        var items = await host.BuildAsync();

        Assert.Equal([series.Id, first.Id], items[1].Containers.Select(c => c.ExistingItemId!.Value));
        Assert.Equal(series.Id, items[2].Containers[0].ExistingItemId);
        Assert.True(items[2].Containers[1].IsNew);
    }

    [Fact]
    public async Task SeasonWithoutFolder_IsPreferredOverVanishedOne()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "Show/Show S01E01.mkv");
        var series = host.AddExisting<Series>("Show", "Show");
        host.AddExisting<Season>("Show/Season 1", "Season 1", s => (s.ParentId, s.IndexNumber) = (series.Id, 1));
        var season = host.AddExisting<Season>(null, "Season 1", s => (s.ParentId, s.IndexNumber) = (series.Id, 1));

        var item = Assert.Single(await host.BuildAsync());

        Assert.Equal(season.Id, item.Containers[1].ExistingItemId);
    }

    [Fact]
    public async Task SeasonThatGotAFolder_KeepsItem()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv", "Show/Extended/Show.mkv");
        var series = host.AddExisting<Series>("Show", "Show");
        var season = host.AddExisting<Season>(null, "Season 1", s => (s.ParentId, s.IndexNumber) = (series.Id, 1));
        host.AddExisting<Season>(null, "Season Unknown", s => s.ParentId = series.Id);

        await host.BuildAsync();

        var containers = host.Context.Scope.GetContainers().ToDictionary(c => c.Key.Name);
        Assert.Equal(season.Id, containers["Season 1"].ExistingItemId);
        Assert.Equal(host.GetFullPath("Show/Season 1"), containers["Season 1"].Item.Path);
        Assert.True(containers["Extended"].IsNew);
    }

    [Theory]
    [InlineData(CollectionType.homevideos, "Trip/1.jpg", typeof(PhotoAlbum), "Trip")]
    [InlineData(CollectionType.books, "Dune/Dune - Chapter 01.mp3", typeof(Folder), "Dune")]
    [InlineData(CollectionType.movies, "Action/Heat (1995).mkv", typeof(Folder), "Action")]
    [InlineData(CollectionType.movies, "Bond [BoxSet]/Dr No (1995).mkv", typeof(BoxSet), "Bond")]
    [InlineData(CollectionType.music, "Abba/Gold/1.mp3", typeof(MusicArtist), "Abba")]
    public async Task OtherContainers_AreNamedAfterFolder(CollectionType collectionType, string file, Type type, string name)
    {
        // A second file, so that the folder is not the one of a single item.
        using var host = new IdentificationHost(collectionType, file, file.Replace("01", "02", StringComparison.Ordinal).Replace("(1995)", "2", StringComparison.Ordinal));

        await host.BuildAsync();

        var container = host.Context.Scope.GetContainers().Single(c => c.ParentKey is null);
        Assert.Equal((type, name), (container.Item.GetType(), container.Item.Name));
        Assert.Equal(host.GetFullPath(file.Split('/')[0]), container.Item.Path);
    }

    private static T GetContainer<T>(IdentificationHost host)
        where T : BaseItem
        => Assert.Single(host.Context.Scope.GetContainers().Select(c => c.Item).OfType<T>());
}
