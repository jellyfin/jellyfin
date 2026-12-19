using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Enrichment.ByName;

/// <summary>
/// Enriches studios.
/// </summary>
internal sealed class StudioEnricher : MetadataEnricher<Studio, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="StudioEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public StudioEnricher(EnrichmentServices services)
        : base(services)
    {
    }
}
