using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Aggregation;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// Where each enricher takes every single value from, if several sources know it.
/// </summary>
[Collection(ServerHostTests.Name)]
public class MetadataSourceTests
{
    private static readonly Dictionary<string, Func<Scenario, Task<(string Changes, IReadOnlyList<(string Property, char Sources)> Sources, string People)>>> _types = new(StringComparer.Ordinal)
    {
        [nameof(Movie)] = s => DescribeAsync<Movie, MovieInfo>("Movie (2001)/Movie (2001).mkv", s),
        [nameof(Trailer)] = s => DescribeAsync<Trailer, TrailerInfo>("Movie (2001)/trailers/Trailer.mkv", s),
        [nameof(Video)] = s => DescribeAsync<Video, ItemLookupInfo>("Videos/Video.mkv", s),
        [nameof(MusicVideo)] = s => DescribeAsync<MusicVideo, MusicVideoInfo>("Artist/Song.mkv", s),
        [nameof(Series)] = s => DescribeAsync<Series, SeriesInfo>("Show", s),
        [nameof(Season)] = s => DescribeAsync<Season, SeasonInfo>("Show/Season 1", s),
        [nameof(Episode)] = s => DescribeAsync<Episode, EpisodeInfo>("Show/Season 1/Show S01E02.mkv", s),
        [nameof(MusicArtist)] = s => DescribeAsync<MusicArtist, ArtistInfo>("Artist", s),
        [nameof(MusicAlbum)] = s => DescribeAsync<MusicAlbum, AlbumInfo>("Artist/Album", s),
        [nameof(Audio)] = s => DescribeAsync<Audio, SongInfo>("Artist/Album/01 Song.mp3", s),
        [nameof(Book)] = s => DescribeAsync<Book, BookInfo>("Author/Book.epub", s),
        [nameof(AudioBook)] = s => DescribeAsync<AudioBook, SongInfo>("Author/Book/Book.m4b", s),
        [nameof(Photo)] = s => DescribeAsync<Photo, ItemLookupInfo>("Photos/Photo.jpg", s),
        [nameof(PhotoAlbum)] = s => DescribeAsync<PhotoAlbum, ItemLookupInfo>("Photos", s),
        [nameof(Folder)] = s => DescribeAsync<Folder, ItemLookupInfo>("Folder", s),
        [nameof(BoxSet)] = s => DescribeAsync<BoxSet, BoxSetInfo>("Box [boxset]", s),
        [nameof(Playlist)] = s => DescribeAsync<Playlist, ItemLookupInfo>("Playlist.m3u", s),
        [nameof(Person)] = s => DescribeAsync<Person, PersonLookupInfo>("people/Person", s),
        [nameof(Genre)] = s => DescribeAsync<Genre, ItemLookupInfo>("genres/Genre", s),
        [nameof(MusicGenre)] = s => DescribeAsync<MusicGenre, ItemLookupInfo>("musicgenres/Genre", s),
        [nameof(Studio)] = s => DescribeAsync<Studio, ItemLookupInfo>("studios/Studio", s),
        [nameof(Year)] = s => DescribeAsync<Year, ItemLookupInfo>("years/2001", s)
    };

    private static readonly Dictionary<string, Scenario> _scenarios = new(StringComparer.Ordinal)
    {
        ["New"] = new(),
        ["New, online only"] = new() { HasLocalMetadata = false },
        ["New, not found anywhere"] = new() { HasLocalMetadata = false, HasRemoteMetadata = false },
        ["New, locked by its local metadata"] = new() { IsLocalMetadataLocked = true },
        ["Local metadata changed"] = new() { Change = FileChangeKind.Unchanged, IsLocalMetadataChanged = true },
        ["File changed"] = new() { Change = FileChangeKind.Changed },
        ["Nothing changed"] = new() { Change = FileChangeKind.Unchanged },
        ["Full refresh"] = new() { Change = FileChangeKind.Unchanged, Options = FullRefresh() },
        ["Replace everything"] = new() { Change = FileChangeKind.Unchanged, Options = FullRefresh() with { ReplaceAllMetadata = true } },
        ["Replace everything, not found anywhere"] = new()
        {
            Change = FileChangeKind.Unchanged,
            Options = FullRefresh() with { ReplaceAllMetadata = true },
            HasLocalMetadata = false,
            HasRemoteMetadata = false
        },
        ["Locked"] = new() { Change = FileChangeKind.Unchanged, Options = FullRefresh(), Configure = i => i.IsLocked = true },
        ["Locked fields"] = new()
        {
            Change = FileChangeKind.Unchanged,
            Options = FullRefresh() with { ReplaceAllMetadata = true },
            Configure = i => i.LockedFields = [MetadataField.Name, MetadataField.Genres, MetadataField.Cast, MetadataField.Overview]
        }
    };

    public static TheoryData<string, string> Cases()
        => new(_types.Keys.SelectMany(_ => _scenarios.Keys, (type, scenario) => (type, scenario)));

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Enrich_TakesValuesFromTheRightSources(string type, string scenario)
    {
        var line = MetadataSources.All.Split('\n').Single(l => l.StartsWith($"{type} | {scenario} |", StringComparison.Ordinal));
        var (changes, sources, people) = await _types[type](_scenarios[scenario]);

        var expected = line.Split('|', StringSplitOptions.TrimEntries);
        Assert.Equal((expected[2], expected[4]), (changes, people));
        Assert.True(expected[3].Length == sources.Count, $"{type} has {sources.Count} properties instead of {expected[3].Length}. Add a character for a new one to every line of this type.");
        Assert.Equal(sources.Zip(expected[3], (s, e) => $"{s.Property}: {e}"), sources.Select(s => $"{s.Property}: {s.Sources}"));
    }

    private static ScanRefreshOptions FullRefresh()
        => new() { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ImageRefreshMode = MetadataRefreshMode.FullRefresh };

    private static async Task<(string Changes, IReadOnlyList<(string Property, char Sources)> Sources, string People)> DescribeAsync<T, TLookup>(string path, Scenario scenario)
        where T : BaseItem, IHasLookupInfo<TLookup>, new()
        where TLookup : ItemLookupInfo, new()
    {
        var local = new FakeLocalProvider<T>("Local", _ =>
        {
            var result = SampleMetadata.CreateResult<T>(1);
            result.Item.IsLocked = scenario.IsLocalMetadataLocked;
            return scenario.HasLocalMetadata ? result : null;
        });
        FakeRemoteProvider<T, TLookup>[] remotes =
        [
            new("Remote A", _ => scenario.HasRemoteMetadata ? SampleMetadata.CreateResult<T>(2) : null),
            new("Remote B", _ => scenario.HasRemoteMetadata ? SampleMetadata.CreateResult<T>(3) : null)
        ];

        using var host = new EnrichmentHost([local, .. remotes]);
        var found = host.CreateItem<T>(path);
        IReadOnlyList<PersonInfo> storedPeople = [];
        if (scenario.Change != FileChangeKind.New)
        {
            // With what follows from the metadata, as the scans before this one stored it.
            var known = SampleMetadata.Fill(InMemoryLibraryManager.Clone(found), 4);
            known.DateLastRefreshed = DateTime.UtcNow;
            var options = host.CreateOptions(new() { MetadataRefreshMode = MetadataRefreshMode.None, ImageRefreshMode = MetadataRefreshMode.None });
            var stored = (await host.EnrichAsync(EnrichmentHost.Identify(known, FileChangeKind.Unchanged), options)).Item;
            stored.DateLastRefreshed = DateTime.UtcNow;
            if (scenario.Change == FileChangeKind.Changed)
            {
                stored.DateModified = new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            }

            scenario.Configure?.Invoke(stored);
            host.Library.Items.Add(InMemoryLibraryManager.Clone(stored));
            found = found.IsFolder || found is IItemByName ? (T)InMemoryLibraryManager.Clone(stored) : found;
            storedPeople = [new PersonInfo { Name = "Stored", Type = PersonKind.Actor }];
        }

        host.Library.People[found.Id] = storedPeople;
        local.IsChanged = scenario.IsLocalMetadataChanged;
        var enriched = await host.EnrichAsync(EnrichmentHost.Identify(found, scenario.Change), host.CreateOptions(scenario.Options));

        Assert.True(host.Errors.Count == 0, string.Join(Environment.NewLine, host.Errors));
        var people = enriched.People.Select(p => string.IsNullOrEmpty(p.Role) ? p.Name : $"{p.Name} ({p.Role})");
        return ($"{(enriched.MetadataChanged ? "changed" : "same")}, {remotes.Sum(r => r.Lookups.Count)} lookups", SampleMetadata.DescribeSources((T)enriched.Item), string.Join(", ", people));
    }

    private sealed record Scenario
    {
        public FileChangeKind Change { get; init; } = FileChangeKind.New;

        public ScanRefreshOptions? Options { get; init; }

        public bool HasLocalMetadata { get; init; } = true;

        public bool HasRemoteMetadata { get; init; } = true;

        public bool IsLocalMetadataChanged { get; init; }

        public bool IsLocalMetadataLocked { get; init; }

        public Action<BaseItem>? Configure { get; init; }
    }
}
