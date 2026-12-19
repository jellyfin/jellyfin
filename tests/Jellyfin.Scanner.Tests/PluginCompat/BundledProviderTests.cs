using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Scanner.Enrichment;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Enrichment;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.Plugins.AudioDb;
using MediaBrowser.Providers.Plugins.Tmdb.TV;
using Xunit;

namespace Jellyfin.Scanner.Tests.PluginCompat;

/// <summary>
/// The providers of the TMDb, OMDb, MusicBrainz and TheAudioDB plugins work without changes, on items that are not in the database.
/// </summary>
[Collection(LegacyScannerTests.Name)]
public sealed class BundledProviderTests
{
    private static readonly Type[] _itemTypes =
        [typeof(Movie), typeof(Trailer), typeof(Series), typeof(Season), typeof(Episode), typeof(Person), typeof(BoxSet), typeof(MusicArtist), typeof(MusicAlbum)];

    /// <summary>
    /// Gets every metadata provider with every type it supports, so that a new one cannot be forgotten.
    /// </summary>
    /// <returns>The providers and item types.</returns>
    public static TheoryData<Type, Type> MetadataProviders()
        => new(BundledPluginHost.ProviderTypes.SelectMany(
            p => p.GetInterfaces().Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRemoteMetadataProvider<,>)),
            (provider, contract) => (provider, contract.GetGenericArguments()[0])));

    public static TheoryData<Type> ImageProviders()
        => new(BundledPluginHost.ProviderTypes.Where(p => p.IsAssignableTo(typeof(IRemoteImageProvider))));

    [Theory]
    [MemberData(nameof(MetadataProviders))]
    public async Task Enrich_MetadataProviderAlone_ReturnsMetadata(Type provider, Type itemType)
    {
        using var host = new BundledPluginHost(provider);

        var result = await host.Enrichment.EnrichAsync(host.CreateItem(itemType));

        AssertClean(host);
        Assert.True(result.MetadataChanged);
        Assert.True(result.Item.PremiereDate.HasValue || result.Item.CommunityRating.HasValue || !string.IsNullOrEmpty(result.Item.Overview));
    }

    [Theory]
    [MemberData(nameof(ImageProviders))]
    public async Task Enrich_ImageProviderAlone_ReturnsImages(Type provider)
    {
        // The image providers of TheAudioDB use the metadata providers of the same plugin.
        var supported = 0;
        foreach (var type in _itemTypes)
        {
            using var host = new BundledPluginHost(provider, typeof(AudioDbAlbumProvider), typeof(AudioDbArtistProvider));
            var item = host.CreateItem(type);
            if (host.Enrichment.GetImageProviders(item.Item).Count == 0)
            {
                continue;
            }

            supported++;
            var result = await host.Enrichment.EnrichAsync(item);

            AssertClean(host);
            Assert.True(result.ImagesChanged, type.Name);
            Assert.NotEmpty(result.Images);
        }

        Assert.NotEqual(0, supported);
    }

    [Fact]
    public void ProviderTypes_AllKnown()
    {
        // The one provider that stores items itself does not run during a scan.
        using var host = new BundledPluginHost();
        var providers = host.Enrichment.GetService<ProviderInvoker>().GetProviders((Series)host.CreateItem(typeof(Series)).Item, host.Enrichment.CreateOptions());
        Assert.Equal(["TmdbSeriesProvider", "OmdbItemProvider"], providers.Select(p => p.GetType().Name));

        Type[] covered = [.. MetadataProviders().Select(r => r.Data.Item1), .. ImageProviders().Select(r => r.Data)];

        Assert.Equal([typeof(TmdbMissingEpisodeProvider)], BundledPluginHost.ProviderTypes.Except(covered));
    }

    [Fact]
    public async Task Enrich_MovieByName_IdOfOneProviderReachesTheNext()
    {
        using var host = new BundledPluginHost();

        var result = await host.Enrichment.EnrichAsync(EnrichmentHost.Identify(host.Enrichment.CreateItem<Movie>("Inception (2010)/Inception (2010).mkv")));

        AssertClean(host);
        var movie = Assert.IsType<Movie>(result.Item);
        Assert.Equal(("Inception", 2010, "Overview from TMDb.", "PG-13"), (movie.Name, movie.ProductionYear, movie.Overview, movie.OfficialRating));
        Assert.Equal(["Action", "Science Fiction"], movie.Genres);
        Assert.Equal(["Legendary Pictures"], movie.Studios);
        Assert.Equal(("27205", "tt1375666"), (movie.GetProviderId(MetadataProvider.Tmdb), movie.GetProviderId(MetadataProvider.Imdb)));
        Assert.Equal(87, movie.CriticRating); // Only OMDb has this, and it can only be asked with the ID from TMDb.
        Assert.Equal(["Leonardo DiCaprio", "Christopher Nolan"], result.People.Select(p => p.Name));
        Assert.Equal([ImageType.Backdrop, ImageType.Logo, ImageType.Primary], result.Images.Select(i => i.Type).Order(Comparer<ImageType>.Create((a, b) => string.CompareOrdinal(a.ToString(), b.ToString()))));
    }

    [Fact]
    public async Task Enrich_SeriesSeasonEpisode_IdsOfUnsavedSeriesAreUsed()
    {
        using var host = new BundledPluginHost();
        var series = host.Enrichment.CreateItem<Series>("Breaking Bad");
        var season = host.Enrichment.CreateItem<Season>("Breaking Bad/Season 1", s => s.IndexNumber = 1);
        var episode = host.Enrichment.CreateItem<Episode>(
            "Breaking Bad/Season 1/Breaking Bad S01E02.mkv",
            e =>
            {
                e.IndexNumber = 2;
                e.ParentIndexNumber = 1;
            });

        await host.Enrichment.EnrichAsync(EnrichmentHost.Identify(series));
        await host.Enrichment.EnrichAsync(EnrichmentHost.Identify(season, FileChangeKind.New, series));
        var result = await host.Enrichment.EnrichAsync(EnrichmentHost.Identify(episode, FileChangeKind.New, season, series));

        AssertClean(host);
        Assert.Equal(("1396", "tt0903747"), (series.GetProviderId(MetadataProvider.Tmdb), series.GetProviderId(MetadataProvider.Imdb)));
        Assert.Equal((SeriesStatus.Ended, "Series overview from TMDb.", 96), (series.Status, series.Overview, series.CriticRating));
        Assert.Equal(("3572", "Season overview from TMDb."), (season.GetProviderId(MetadataProvider.Tmdb), season.Overview));
        Assert.Equal(("62086", "tt1054724", "Cat's in the Bag..."), (episode.GetProviderId(MetadataProvider.Tmdb), episode.GetProviderId(MetadataProvider.Imdb), episode.Name));
        Assert.Equal("Bryan Cranston", Assert.Single(result.People).Name);
    }

    [Fact]
    public async Task Enrich_ArtistAndAlbumByName_MusicBrainzIdReachesAudioDb()
    {
        using var host = new BundledPluginHost();
        var artist = host.Enrichment.CreateItem<MusicArtist>("Radiohead");
        var album = host.Enrichment.CreateItem<MusicAlbum>("Radiohead/OK Computer");
        var song = host.Enrichment.CreateItem<Audio>("Radiohead/OK Computer/01 Airbag.mp3", a => a.AlbumArtists = ["Radiohead"]);

        // The artist of an album comes from its songs.
        var context = host.Enrichment.CreateContext();
        await host.Enrichment.EnrichAsync(EnrichmentHost.Identify(song, FileChangeKind.New, album, artist), context: context);
        var albumResult = await host.Enrichment.EnrichAsync(EnrichmentHost.Identify(album, FileChangeKind.New, artist), context: context);
        var artistResult = await host.Enrichment.EnrichAsync(EnrichmentHost.Identify(artist), context: context);

        AssertClean(host);
        Assert.Equal((OnlineResponses.ReleaseGroupId, "2110231"), (album.GetProviderId(MetadataProvider.MusicBrainzReleaseGroup), album.GetProviderId(MetadataProvider.AudioDbAlbum)));
        Assert.Equal(("Description from TheAudioDB.", 1997), (album.Overview, album.ProductionYear));
        Assert.Equal(["Parlophone"], album.Studios);
        Assert.Equal((OnlineResponses.ArtistId, "111239"), (artist.GetProviderId(MetadataProvider.MusicBrainzArtist), artist.GetProviderId(MetadataProvider.AudioDbArtist)));
        Assert.Equal(("Biography from TheAudioDB.", 1991), (artist.Overview, artist.ProductionYear));
        Assert.Contains(albumResult.Images, i => i.Type == ImageType.Primary);
        Assert.Contains(artistResult.Images, i => i.Type == ImageType.Logo);
    }

    [Fact]
    public async Task Enrich_PersonAndBoxSetByName_AreFound()
    {
        using var host = new BundledPluginHost();

        var person = await host.Enrichment.EnrichAsync(EnrichmentHost.Identify(host.Enrichment.CreateItem<Person>("people/Leonardo DiCaprio")));
        var boxSet = await host.Enrichment.EnrichAsync(EnrichmentHost.Identify(host.Enrichment.CreateItem<BoxSet>("The Dark Knight")));

        AssertClean(host);
        Assert.Equal(("6193", "Biography from TMDb."), (person.Item.GetProviderId(MetadataProvider.Tmdb), person.Item.Overview));
        Assert.Equal(("263", "Collection overview from TMDb."), (boxSet.Item.GetProviderId(MetadataProvider.Tmdb), boxSet.Item.Overview));
    }

    /// <summary>
    /// Every request was answered, nothing failed, and nothing was written.
    /// </summary>
    private static void AssertClean(BundledPluginHost host)
    {
        Assert.True(host.Server.UnexpectedRequests.IsEmpty, string.Join(Environment.NewLine, host.Server.UnexpectedRequests));
        Assert.True(host.Enrichment.Errors.Count == 0, string.Join(Environment.NewLine, host.Enrichment.Errors));
        Assert.Empty(host.Enrichment.Writes);
    }
}
