using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Enriches photo albums.
/// </summary>
internal sealed class PhotoAlbumEnricher : MetadataEnricher<PhotoAlbum, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PhotoAlbumEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public PhotoAlbumEnricher(EnrichmentServices services)
        : base(services)
    {
    }
}
