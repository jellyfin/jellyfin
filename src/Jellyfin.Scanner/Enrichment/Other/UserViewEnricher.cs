using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Enriches views.
/// </summary>
internal sealed class UserViewEnricher : MetadataEnricher<UserView, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UserViewEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public UserViewEnricher(EnrichmentServices services)
        : base(services)
    {
    }
}
