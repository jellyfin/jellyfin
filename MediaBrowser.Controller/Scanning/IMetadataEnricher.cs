using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 3: adds metadata, images and probe results to an identified item.
/// </summary>
/// <remarks>
/// An enricher runs the existing local and remote metadata providers (the same plugin contracts as
/// today: <c>IRemoteMetadataProvider</c>, <c>*Info</c> lookups, <c>MetadataResult</c>) against the
/// detached carrier and merges their results in memory. It may download images to the item's metadata
/// folder and may probe media files when <see cref="EnrichmentOptions.AllowMediaProbe"/> is set.
/// <para>
/// An enricher must not write to the database (no repositories, no <c>ILibraryManager</c> create or
/// update calls, no <c>BaseItem.UpdateToRepositoryAsync</c>), must not persist people, genres or studios,
/// and must not start its own parallel work; the orchestrator fans out over items and applies per-provider
/// rate limits. It must be thread safe.
/// </para>
/// <para>
/// Providers of an episode or a season look up the IDs of its series, so a series is enriched first, then its seasons,
/// then its episodes. Music is the other way round: albums and artists derive their metadata from the songs in them, so the
/// songs come first, and the album and artist get them from the <see cref="FileScanScope"/>.
/// </para>
/// <para>
/// Each item has one enricher. If several handle it, the one registered last is used, so a plugin can replace a built-in one.
/// To change or add to what the built-in one finds, use an <see cref="IEnrichmentInterceptor"/>.
/// </para>
/// </remarks>
public interface IMetadataEnricher
{
    /// <summary>
    /// Checks whether this enricher handles an item.
    /// </summary>
    /// <param name="item">The identified item.</param>
    /// <returns><c>true</c> if <see cref="EnrichAsync"/> should be called.</returns>
    bool CanEnrich(IdentifiedItem item);

    /// <summary>
    /// Enriches an item.
    /// </summary>
    /// <param name="item">The identified item.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="options">The enrichment options.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The enriched item.</returns>
    ValueTask<EnrichedItem> EnrichAsync(IdentifiedItem item, ScanContext context, EnrichmentOptions options, CancellationToken cancellationToken);
}
