using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// Files go through all stages up to the third, with nothing in the database.
/// </summary>
[Collection(LegacyScannerTests.Name)]
public sealed class FullScanTests
{
    [Fact]
    public async Task Scan_Series_EpisodesKnowTheirUnsavedParents()
    {
        var series = new FakeRemoteProvider<Series, SeriesInfo>("Series", info =>
        {
            var found = new Series { Name = info.Name + " (found)" };
            found.SetProviderId(MetadataProvider.Tmdb, "1396");
            return new MetadataResult<Series> { HasMetadata = true, Item = found };
        });
        var seasons = new FakeRemoteProvider<Season, SeasonInfo>("Season", _ => null);
        var episodes = new FakeRemoteProvider<Episode, EpisodeInfo>("Episode", _ => null);
        using var host = new EnrichmentHost([series, seasons, episodes]);
        AddFiles(host, "Show/Season 1/Show S01E01.mkv", "Show/Season 1/Show S01E02.mkv", "Show/extras/Interview.mkv", "Flat/Flat S02E05.mkv");

        var items = await host.ScanAsync(CollectionType.tvshows);

        Assert.Equal(["Flat", "Show"], series.Lookups.Select(l => l.Name).Order());
        Assert.Equal([1, 2], seasons.Lookups.Select(l => l.IndexNumber!.Value).Order());
        Assert.Equal(3, episodes.Lookups.Count);
        Assert.All(seasons.Lookups.Select(l => l.SeriesProviderIds).Concat(episodes.Lookups.Select(l => l.SeriesProviderIds)), ids => Assert.Equal("1396", ids["Tmdb"]));

        Assert.Equal(
            ["Flat (found) | Season 2 | 2x5", "Show (found) | Season 1 | 1x1", "Show (found) | Season 1 | 1x2"],
            items.Select(i => i.Item).OfType<Episode>().Select(e => $"{e.SeriesName} | {e.SeasonName} | {e.ParentIndexNumber}x{e.IndexNumber}").Order());

        // Also those of the flat folder, whose season has no path.
        Assert.All(items.Select(i => i.Item).OfType<Episode>(), e => Assert.Contains(items, i => i.Item is Season && i.Item.Id.Equals(e.SeasonId)));

        var extra = Assert.Single(items, i => i.Item.ExtraType is not null).Item;
        Assert.Equal("Show (found)", Assert.Single(items, i => i.Item.Id.Equals(extra.OwnerId)).Item.Name);
        AssertNothingWritten(host);
    }

    [Fact]
    public async Task Scan_Music_AlbumAndArtistTakeMetadataFromSongs()
    {
        var songs = new FakeLocalProvider<Audio>("Tags", _ => new MetadataResult<Audio>
        {
            HasMetadata = true,
            Item = new Audio { Album = "The Album", AlbumArtists = ["Artist"], Artists = ["Artist", "Guest"], Genres = ["Rock"] }
        });
        var albums = new FakeRemoteProvider<MusicAlbum, AlbumInfo>("Albums", _ => null);
        using var host = new EnrichmentHost([songs, albums]);
        AddFiles(host, "Artist/Album/01 First.mp3", "Artist/Album/02 Second.mp3");

        var items = await host.ScanAsync(CollectionType.music);

        var album = Assert.Single(items, i => i.Item is MusicAlbum);
        Assert.Equal(("The Album", "Artist"), (album.Item.Name, string.Join(',', ((MusicAlbum)album.Item).AlbumArtists)));
        Assert.Equal(["Rock"], album.Item.Genres);
        Assert.Equal(["Artist", "Artist", "Guest"], album.People.Select(p => p.Name).Order());
        Assert.Equal("The Album", Assert.Single(albums.Lookups).Name);
        Assert.Equal(["Rock"], Assert.Single(items, i => i.Item is MusicArtist).Item.Genres);
        Assert.Equal(2, items.Count(i => i.Item is Audio));
        AssertNothingWritten(host);
    }

    private static void AddFiles(EnrichmentHost host, params string[] paths)
        => System.Array.ForEach(paths, p => host.FileSystem.AddFile(EnrichmentHost.LibraryPath + "/" + p));

    private static void AssertNothingWritten(EnrichmentHost host)
    {
        Assert.Empty(host.Writes);
        Assert.True(host.Errors.Count == 0, string.Join(System.Environment.NewLine, host.Errors));
    }
}
