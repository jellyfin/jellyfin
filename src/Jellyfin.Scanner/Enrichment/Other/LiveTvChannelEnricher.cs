using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Enriches Live TV channels.
/// </summary>
internal sealed class LiveTvChannelEnricher : MetadataEnricher<LiveTvChannel, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LiveTvChannelEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public LiveTvChannelEnricher(EnrichmentServices services)
        : base(services)
    {
    }
}
