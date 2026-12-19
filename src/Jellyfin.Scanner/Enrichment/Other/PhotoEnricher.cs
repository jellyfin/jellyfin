using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Enriches photos.
/// </summary>
internal sealed class PhotoEnricher : MetadataEnricher<Photo, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PhotoEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public PhotoEnricher(EnrichmentServices services)
        : base(services)
    {
    }
}
