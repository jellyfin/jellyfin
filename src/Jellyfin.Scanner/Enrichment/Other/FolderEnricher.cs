using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Enriches folders that are nothing more specific.
/// </summary>
internal sealed class FolderEnricher : MetadataEnricher<Folder, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FolderEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public FolderEnricher(EnrichmentServices services)
        : base(services)
    {
    }
}
