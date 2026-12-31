using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Enrichment.ByName;

/// <summary>
/// Enriches genres.
/// </summary>
internal sealed class GenreEnricher : MetadataEnricher<Genre, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GenreEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public GenreEnricher(EnrichmentServices services)
        : base(services)
    {
    }
}
