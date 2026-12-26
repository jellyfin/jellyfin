using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Enriches the folder that contains the folders of all libraries.
/// </summary>
internal sealed class AggregateFolderEnricher : MetadataEnricher<AggregateFolder, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AggregateFolderEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public AggregateFolderEnricher(EnrichmentServices services)
        : base(services)
    {
    }
}
