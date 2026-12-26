using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Enrichment.ByName;

/// <summary>
/// Enriches music genres.
/// </summary>
internal sealed class MusicGenreEnricher : MetadataEnricher<MusicGenre, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MusicGenreEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public MusicGenreEnricher(EnrichmentServices services)
        : base(services)
    {
    }
}
