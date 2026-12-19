using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 3: sees each item with all its metadata, images, people and streams, and can change them before they are stored.
/// </summary>
/// <remarks>
/// It is also called when a single item is refreshed, and for a new item that could not be enriched. Songs come before their
/// album, so the album gets its metadata from the changed songs. To get the metadata in another way, use an
/// <see cref="IMetadataEnricher"/> or a metadata provider.
/// </remarks>
public interface IEnrichmentInterceptor : IScanInterceptor
{
    /// <summary>
    /// Sees an item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="options">The options it was enriched with.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>
    /// The item to go on with. After a change, set <see cref="EnrichedItem.MetadataChanged"/> or
    /// <see cref="EnrichedItem.ImagesChanged"/>, because an item without changes is not stored.
    /// </returns>
    ValueTask<EnrichedItem> InterceptAsync(EnrichedItem item, ScanContext context, EnrichmentOptions options, CancellationToken cancellationToken);
}
