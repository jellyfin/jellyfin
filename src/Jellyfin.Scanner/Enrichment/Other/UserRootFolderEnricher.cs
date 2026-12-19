using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Enriches the folder that contains all libraries.
/// </summary>
internal sealed class UserRootFolderEnricher : MetadataEnricher<UserRootFolder, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UserRootFolderEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public UserRootFolderEnricher(EnrichmentServices services)
        : base(services)
    {
    }
}
