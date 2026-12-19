using System;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Tests.Aggregation;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// The library manager has the parents of an item in its cache while the item is enriched.
/// </summary>
[Collection(LegacyScannerTests.Name)]
public sealed class ParentCacheTests : IDisposable
{
    private readonly EnrichmentHost _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task NewParents_AreFoundByTheirId()
    {
        // The library folder is stored, what is in it is not.
        var library = new Folder { Id = Guid.NewGuid(), Name = "Library", Path = EnrichmentHost.LibraryPath };
        _host.Library.Items.Add(library);
        var series = _host.CreateItem<Series>("Show", s => s.ParentId = library.Id);
        var season = _host.CreateItem<Season>("Show/Season 1", s => s.ParentId = series.Id);
        var episode = _host.CreateItem<Episode>("Show/Season 1/Show S01E01.mkv");

        await _host.EnrichAsync(EnrichmentHost.Identify(episode, FileChangeKind.New, season, series));

        Assert.Equal([season, series, library], episode.GetParents());
        Assert.Same(series, episode.Series);
        Assert.Same(season, episode.Season);

        // The file itself is not stored yet, so nobody should find it.
        Assert.DoesNotContain(episode.Id, _host.Library.Cache.Keys);
    }

    [Fact]
    public async Task ChangedParent_IsUsedInsteadOfStoredOne()
    {
        var series = _host.CreateItem<Series>("Show", s => s.Name = "New name");
        var stored = InMemoryLibraryManager.Clone(series);
        stored.Name = "Stored name";
        _host.Library.Items.Add(stored);

        var result = await _host.EnrichAsync(EnrichmentHost.Identify(_host.CreateItem<Season>("Show/Season 1"), FileChangeKind.New, series));

        Assert.Equal("New name", Assert.IsType<Season>(result.Item).SeriesName);
    }

    /// <summary>
    /// A known owner is found in the database. What Stage 2.5 has of it must not replace that, because it has no metadata.
    /// </summary>
    /// <param name="isOwnerKnown">Whether the owner is stored.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Extra_NewOwnerAndItsParentsAreFound(bool isOwnerKnown)
    {
        var storedId = Guid.NewGuid();
        _host.FileSystem.AddFile(EnrichmentHost.LibraryPath + "/Movie/Movie.mkv");
        _host.FileSystem.AddFile(EnrichmentHost.LibraryPath + "/Movie/trailers/Trailer.mkv");
        var (context, results) = await _host.IdentifyAsync(CollectionType.movies);
        var movieResult = Assert.Single(results, r => r.File.Path.EndsWith("Movie.mkv", StringComparison.Ordinal));
        var trailerResult = Assert.Single(results, r => r != movieResult);
        if (isOwnerKnown)
        {
            movieResult = movieResult with { File = movieResult.File with { KnownItemId = storedId } };
        }

        // The extra can be found first.
        var builder = _host.GetService<IdentifiedItemBuilder>();
        var trailer = await builder.BuildAsync(trailerResult, context, TestContext.Current.CancellationToken);
        var movie = await builder.BuildAsync(movieResult, context, TestContext.Current.CancellationToken);
        await _host.EnrichAsync(trailer!, context: context);

        Assert.Equal(movie!.Item.Id, trailer!.Item.OwnerId);
        Assert.Equal(!isOwnerKnown, _host.Library.Cache.Values.Contains(movie.Item));
        Assert.All(movie.Containers, c => Assert.Contains(c.Item, _host.Library.Cache.Values));
        Assert.DoesNotContain(trailer.Item, _host.Library.Cache.Values);
    }
}
