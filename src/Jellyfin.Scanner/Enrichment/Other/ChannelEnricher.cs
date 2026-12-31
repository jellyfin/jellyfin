using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Enriches channels.
/// </summary>
internal sealed class ChannelEnricher : MetadataEnricher<Channel, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ChannelEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public ChannelEnricher(EnrichmentServices services)
        : base(services)
    {
    }
}
