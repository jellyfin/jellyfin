using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Scanner.Enrichment;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Xunit;

namespace Jellyfin.Scanner.Tests.Enrichment;

[Collection(LegacyScannerTests.Name)]
public class ProviderInvokerTests
{
    /// <summary>
    /// Gets library options, with the providers that have to run in this order.
    /// </summary>
    /// <returns>The cases.</returns>
    public static TheoryData<string, string[]> Cases() => new()
    {
        { "defaults", ["Local A", "Local B", "Remote A", "Remote B", "Custom"] },
        { "other order", ["Local B", "Local A", "Remote B", "Remote A", "Custom"] },
        { "one online provider", ["Local A", "Local B", "Remote B", "Custom"] },
        { "other type", ["Local A", "Local B", "Remote A", "Remote B", "Custom"] },
        { "extra", ["Local A", "Local B", "Custom"] },
        { "locked", ["Local A", "Local B"] }
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void GetProviders_LibraryOptions_SameAsLegacy(string name, string[] expected)
    {
        using var host = new EnrichmentHost(CreateProviders());
        var movie = host.CreateItem<Movie>("Movie/Movie.mkv");
        switch (name)
        {
            case "other order":
                host.LibraryOptions.LocalMetadataReaderOrder = ["Local B", "Local A"];
                host.LibraryOptions.TypeOptions = [CreateTypeOptions(nameof(Movie), "Remote B", "Remote A")];
                break;
            case "one online provider":
                host.LibraryOptions.TypeOptions = [CreateTypeOptions(nameof(Movie), "Remote B")];
                break;
            case "other type":
                host.LibraryOptions.TypeOptions = [CreateTypeOptions(nameof(Series), "Remote B")];
                break;
            case "extra":
                movie.ExtraType = ExtraType.BehindTheScenes;
                break;
            case "locked":
                movie.IsLocked = true;
                break;
        }

        var providers = host.GetService<ProviderInvoker>().GetProviders(movie, host.CreateOptions()).ToList();

        Assert.Equal(host.GetService<IProviderManager>().GetMetadataProviders<Movie>(movie, host.LibraryOptions), providers);

        // Only the order among those of one kind matters, because each kind runs on its own.
        Assert.Equal(expected, providers.Select(p => p.Name).OrderBy(n => n.StartsWith("Local", StringComparison.Ordinal) ? 0 : n == "Custom" ? 2 : 1));
    }

    [Fact]
    public void GetProviders_OnlineProvidersDisabled_OnlyOthers()
    {
        using var host = new EnrichmentHost(CreateProviders());
        var options = host.CreateOptions(new ScanRefreshOptions { EnableRemoteProviders = false });

        var providers = host.GetService<ProviderInvoker>().GetProviders(host.CreateItem<Movie>("Movie/Movie.mkv"), options);

        Assert.DoesNotContain(providers, p => p is IRemoteMetadataProvider);
        Assert.Contains(providers, p => p is ILocalMetadataProvider);
    }

    [Fact]
    public async Task Enrich_PluginProvider_GetsLookupOfItem()
    {
        var provider = new FakeRemoteProvider<Movie, MovieInfo>("Plugin", _ => null);
        using var host = new EnrichmentHost([provider]);
        host.LibraryOptions.PreferredMetadataLanguage = "de";
        host.LibraryOptions.MetadataCountryCode = "AT";
        var movie = host.CreateItem<Movie>("Movie (2001)/Movie (2001).mkv", m =>
        {
            m.ProductionYear = 2001;
            m.SetProviderId(MetadataProvider.Imdb, "tt0000001");
        });

        await host.EnrichAsync(EnrichmentHost.Identify(movie));

        var lookup = Assert.Single(provider.Lookups);
        Assert.Equal("Movie (2001)", lookup.Name);
        Assert.Equal(2001, lookup.Year);
        Assert.Equal(movie.Path, lookup.Path);
        Assert.Equal("tt0000001", lookup.GetProviderId(MetadataProvider.Imdb));
        Assert.Equal("de", lookup.MetadataLanguage);
        Assert.Equal("AT", lookup.MetadataCountryCode);
        Assert.True(lookup.IsAutomated);
    }

    [Fact]
    public async Task Enrich_ChosenSearchResult_ReplacesWhatIsLookedUp()
    {
        var provider = new FakeRemoteProvider<Movie, MovieInfo>("Plugin", _ => null);
        using var host = new EnrichmentHost([provider]);
        var movie = host.CreateItem<Movie>("Movie (2001)/Movie (2001).mkv", m => m.SetProviderId(MetadataProvider.Imdb, "tt0000001"));
        var other = host.CreateItem<Movie>("Other (2002)/Other (2002).mkv", m => m.SetProviderId(MetadataProvider.Imdb, "tt0000003"));
        var result = new RemoteSearchResult { Name = "Right one", ProductionYear = 1999, ProviderIds = new() { ["Imdb"] = "tt0000002" } };

        await EnrichAsync(host, movie, result, movie.Id);
        await EnrichAsync(host, other, result, movie.Id);

        Assert.Equal(
            [("Right one", 1999, "tt0000002"), ("Other (2002)", (int?)2002, "tt0000003")],
            provider.Lookups.Select(l => (l.Name, l.Year, l.GetProviderId(MetadataProvider.Imdb))));
        Assert.Equal("tt0000002", movie.GetProviderId(MetadataProvider.Imdb));
        Assert.Equal("tt0000003", other.GetProviderId(MetadataProvider.Imdb));
    }

    [Fact]
    public async Task Enrich_ChosenSearchResult_IsTheSeriesOfItsEpisodes()
    {
        var provider = new FakeRemoteProvider<Episode, EpisodeInfo>("Plugin", _ => null);
        using var host = new EnrichmentHost([provider]);
        var episode = host.CreateItem<Episode>("Show/Show S01E01.mkv", e => e.SetProviderId(MetadataProvider.Tvdb, "1"));

        await EnrichAsync(host, episode, new RemoteSearchResult { Name = "Show", ProviderIds = new() { ["Tmdb"] = "2" } }, Guid.NewGuid());

        var lookup = Assert.Single(provider.Lookups);
        Assert.Equal("2", lookup.SeriesProviderIds["Tmdb"]);
        Assert.Empty(lookup.ProviderIds);

        // Its old ID belongs to an episode of the wrong series, and the new one to the series.
        Assert.Empty(episode.ProviderIds);
    }

    [Fact]
    public async Task Enrich_SecondProvider_GetsIdsOfFirst()
    {
        var first = new FakeRemoteProvider<Movie, MovieInfo>("First", _ =>
        {
            var result = new MetadataResult<Movie> { HasMetadata = true, Item = new Movie() };
            result.Item.SetProviderId(MetadataProvider.Imdb, "tt0000001");
            return result;
        });
        var ids = new List<string?>();
        var second = new FakeRemoteProvider<Movie, MovieInfo>("Second", l =>
        {
            ids.Add(l.GetProviderId(MetadataProvider.Imdb));
            return null;
        });
        using var host = new EnrichmentHost([first, second]);

        await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv")));

        Assert.Equal(["tt0000001"], ids);
    }

    /// <summary>
    /// The database has neither the series nor the season yet.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Enrich_NewEpisodeOfNewSeries_LookupHasIdsOfSeries()
    {
        var seriesProvider = new FakeRemoteProvider<Series, SeriesInfo>("Series", _ =>
        {
            var result = new MetadataResult<Series> { HasMetadata = true, Item = new Series { Name = "The Show" } };
            result.Item.SetProviderId(MetadataProvider.Tmdb, "123");
            return result;
        });
        var seasonProvider = new FakeRemoteProvider<Season, SeasonInfo>("Season", _ => null);
        var episodeProvider = new FakeRemoteProvider<Episode, EpisodeInfo>("Episode", _ => null);
        using var host = new EnrichmentHost([seriesProvider, seasonProvider, episodeProvider]);
        var series = host.CreateItem<Series>("Show");
        var season = host.CreateItem<Season>("Show/Season 1", s => s.IndexNumber = 1);
        var episode = host.CreateItem<Episode>("Show/Season 1/Show S01E02.mkv", e => (e.ParentIndexNumber, e.IndexNumber) = (1, 2));

        await host.EnrichAsync(EnrichmentHost.Identify(series));
        await host.EnrichAsync(EnrichmentHost.Identify(season, FileChangeKind.New, series));
        var result = await host.EnrichAsync(EnrichmentHost.Identify(episode, FileChangeKind.New, season, series));

        Assert.Equal("123", Assert.Single(seasonProvider.Lookups).SeriesProviderIds["Tmdb"]);
        var lookup = Assert.Single(episodeProvider.Lookups);
        Assert.Equal("123", lookup.SeriesProviderIds["Tmdb"]);
        Assert.Equal((1, 2), (lookup.ParentIndexNumber, lookup.IndexNumber));
        var enriched = Assert.IsType<Episode>(result.Item);
        Assert.Equal((series.Id, season.Id), (enriched.SeriesId, enriched.SeasonId));
        Assert.Equal("The Show", enriched.SeriesName);
        Assert.Equal(series.PresentationUniqueKey, enriched.SeriesPresentationUniqueKey);
        Assert.Empty(host.Writes);
    }

    [Fact]
    public async Task Enrich_CustomProviders_RunBeforeAndAfterOthers()
    {
        var order = new List<string>();
        object[] providers =
        [
            new FakeCustomProvider<Movie>("After", m => Log("After " + m.Overview)),
            new FakeRemoteProvider<Movie, MovieInfo>("Remote", _ =>
            {
                Log("Remote");
                return new MetadataResult<Movie> { HasMetadata = true, Item = new Movie { Overview = "found" } };
            }),
            new FakePreRefreshProvider(m => Log("Before " + m.Overview))
        ];
        using var host = new EnrichmentHost(providers);

        await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv")));

        Assert.Equal(["Before ", "Remote", "After found"], order);

        ItemUpdateType Log(string entry)
        {
            order.Add(entry);
            return ItemUpdateType.None;
        }
    }

    // Somebody has chosen the result for the item with the ID.
    private static Task EnrichAsync(EnrichmentHost host, BaseItem item, RemoteSearchResult result, Guid chosenId)
    {
        var refreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, SearchResult = result };
        var context = host.CreateContext();
        return host.EnrichAsync(
            EnrichmentHost.Identify(item),
            host.CreateOptions(refreshOptions),
            new ScanContext(new ScanRequest { Mode = ScanMode.MetadataOnly, ItemIds = [chosenId], RefreshOptions = refreshOptions }, context.Root, context.Scope, context.DirectoryService));
    }

    private static IEnumerable<object> CreateProviders() =>
    [
        new FakeCustomProvider<Movie>("Custom", _ => ItemUpdateType.None),
        new FakeRemoteProvider<Movie, MovieInfo>("Remote A", _ => null),
        new FakeRemoteProvider<Movie, MovieInfo>("Remote B", _ => null),
        new FakeLocalProvider<Movie>("Local A", _ => null),
        new FakeLocalProvider<Movie>("Local B", _ => null),
        new FakeRemoteProvider<Series, SeriesInfo>("Remote A", _ => null)
    ];

    private static TypeOptions CreateTypeOptions(string type, params string[] providers)
        => new() { Type = type, MetadataFetchers = providers, MetadataFetcherOrder = providers };

    private sealed class FakePreRefreshProvider(Func<Movie, ItemUpdateType> fetch) : ICustomMetadataProvider<Movie>, IPreRefreshProvider
    {
        public string Name => "Before";

        public Task<ItemUpdateType> FetchAsync(Movie item, MetadataRefreshOptions options, System.Threading.CancellationToken cancellationToken)
            => Task.FromResult(fetch(item));
    }
}
