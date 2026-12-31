using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Enriches the libraries themselves, which only have a name and images.
/// </summary>
internal sealed class CollectionFolderEnricher : MetadataEnricher<CollectionFolder, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionFolderEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public CollectionFolderEnricher(EnrichmentServices services)
        : base(services)
    {
    }
}
