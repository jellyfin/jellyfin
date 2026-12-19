using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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
/// Each enricher ends up with the same metadata as the legacy scanner.
/// </summary>
[Collection(LegacyScannerTests.Name)]
public class LegacyComparisonTests
{
    private static readonly Dictionary<string, Func<Scenario, Task>> _types = new(StringComparer.Ordinal)
    {
        [nameof(Movie)] = s => CompareAsync<Movie, MovieInfo>("Movie (2001)/Movie (2001).mkv", s),
        [nameof(Trailer)] = s => CompareAsync<Trailer, TrailerInfo>("Movie (2001)/trailers/Trailer.mkv", s),
        [nameof(Video)] = s => CompareAsync<Video, ItemLookupInfo>("Videos/Video.mkv", s),
        [nameof(MusicVideo)] = s => CompareAsync<MusicVideo, MusicVideoInfo>("Artist/Song.mkv", s),
        [nameof(Series)] = s => CompareAsync<Series, SeriesInfo>("Show", s),
        [nameof(Season)] = s => CompareAsync<Season, SeasonInfo>("Show/Season 1", s),
        [nameof(Episode)] = s => CompareAsync<Episode, EpisodeInfo>("Show/Season 1/Show S01E02.mkv", s),
        [nameof(MusicArtist)] = s => CompareAsync<MusicArtist, ArtistInfo>("Artist", s),
        [nameof(MusicAlbum)] = s => CompareAsync<MusicAlbum, AlbumInfo>("Artist/Album", s),
        [nameof(Audio)] = s => CompareAsync<Audio, SongInfo>("Artist/Album/01 Song.mp3", s),
        [nameof(Book)] = s => CompareAsync<Book, BookInfo>("Author/Book.epub", s),
        [nameof(AudioBook)] = s => CompareAsync<AudioBook, SongInfo>("Author/Book/Book.m4b", s),
        [nameof(Photo)] = s => CompareAsync<Photo, ItemLookupInfo>("Photos/Photo.jpg", s),
        [nameof(PhotoAlbum)] = s => CompareAsync<PhotoAlbum, ItemLookupInfo>("Photos", s),
        [nameof(Folder)] = s => CompareAsync<Folder, ItemLookupInfo>("Folder", s),
        [nameof(BoxSet)] = s => CompareAsync<BoxSet, BoxSetInfo>("Box [boxset]", s),
        [nameof(Playlist)] = s => CompareAsync<Playlist, ItemLookupInfo>("Playlist.m3u", s),
        [nameof(Person)] = s => CompareAsync<Person, PersonLookupInfo>("people/Person", s),
        [nameof(Genre)] = s => CompareAsync<Genre, ItemLookupInfo>("genres/Genre", s),
        [nameof(MusicGenre)] = s => CompareAsync<MusicGenre, ItemLookupInfo>("musicgenres/Genre", s),
        [nameof(Studio)] = s => CompareAsync<Studio, ItemLookupInfo>("studios/Studio", s),
        [nameof(Year)] = s => CompareAsync<Year, ItemLookupInfo>("years/2001", s)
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
    public Task Enrich_SameInput_SameMetadata(string type, string scenario) => _types[type](_scenarios[scenario]);

    private static ScanRefreshOptions FullRefresh()
        => new() { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ImageRefreshMode = MetadataRefreshMode.FullRefresh };

    private static async Task CompareAsync<T, TLookup>(string path, Scenario scenario)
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
        var legacy = InMemoryLibraryManager.Clone(found);
        if (scenario.Change != FileChangeKind.New)
        {
            SampleMetadata.Fill(legacy, 4);
            legacy.DateLastRefreshed = DateTime.UtcNow;

            // Sets what follows from the metadata, as the scans before this one did.
            await host.RefreshLegacyAsync(legacy, new() { MetadataRefreshMode = MetadataRefreshMode.None, ImageRefreshMode = MetadataRefreshMode.None });
            host.ClearWrites();
            if (scenario.Change == FileChangeKind.Changed)
            {
                legacy.DateModified = new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            }

            scenario.Configure?.Invoke(legacy);
            host.Library.Items.Add(InMemoryLibraryManager.Clone(legacy));
            found = found.IsFolder || found is IItemByName ? InMemoryLibraryManager.Clone(legacy) : found;
        }

        // The legacy scanner writes nobody if nobody was found, which keeps these.
        IReadOnlyList<PersonInfo> storedPeople = scenario.Change == FileChangeKind.New ? [] : [new PersonInfo { Name = "Stored", Type = PersonKind.Actor }];
        host.Library.People[found.Id] = storedPeople;

        local.IsChanged = scenario.IsLocalMetadataChanged;
        var enriched = await host.EnrichAsync(EnrichmentHost.Identify(found, scenario.Change), host.CreateOptions(scenario.Options));
        Assert.Empty(host.Writes);
        var lookups = TakeLookups();

        await host.RefreshLegacyAsync(legacy, scenario.Options);
        Assert.Equal(TakeLookups(), lookups);
        Assert.Equal(host.Writes.Any(w => w.StartsWith("Item", StringComparison.Ordinal)), enriched.MetadataChanged);

        // Only the second scan of the legacy scanner updates what follows from the new metadata.
        local.IsChanged = false;
        await host.RefreshLegacyAsync(legacy);

        var differences = string.Join(Environment.NewLine, SampleMetadata.Describe(legacy).Zip(SampleMetadata.Describe(enriched.Item)).Where(v => v.First != v.Second));
        Assert.True(differences.Length == 0, differences);
        Assert.Equal(SampleMetadata.Describe(found.SupportsPeople ? host.StoredPeople ?? storedPeople : []), SampleMetadata.Describe(enriched.People));
        Assert.True(host.Errors.Count == 0, string.Join(Environment.NewLine, host.Errors));

        List<string> TakeLookups()
        {
            var result = remotes.SelectMany(r => r.Lookups.Select(l => r.Name + JsonSerializer.Serialize(l))).ToList();
            Array.ForEach(remotes, r => r.Lookups.Clear());
            return result;
        }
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
