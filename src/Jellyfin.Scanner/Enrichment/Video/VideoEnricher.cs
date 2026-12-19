using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Enrichment.Video;

/// <summary>
/// Enriches home videos, and extras that are not trailers.
/// </summary>
internal sealed class VideoEnricher : MetadataEnricher<MediaBrowser.Controller.Entities.Video, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="VideoEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public VideoEnricher(EnrichmentServices services)
        : base(services)
    {
    }
}
