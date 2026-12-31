using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Enrichment.ByName;

/// <summary>
/// Enriches years.
/// </summary>
internal sealed class YearEnricher : MetadataEnricher<Year, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="YearEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public YearEnricher(EnrichmentServices services)
        : base(services)
    {
    }
}
