using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Enrichment.Tv;

/// <summary>
/// Enriches series. Runs before the seasons and episodes of the series, whose providers need its IDs.
/// </summary>
internal sealed class SeriesEnricher : MetadataEnricher<Series, SeriesInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SeriesEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public SeriesEnricher(EnrichmentServices services)
        : base(services)
    {
    }

    /// <inheritdoc />
    protected override void MergeData(MetadataResult<Series> source, MetadataResult<Series> target, MetadataField[] lockedFields, bool replaceData, bool mergeMetadataSettings)
    {
        base.MergeData(source, target, lockedFields, replaceData, mergeMetadataSettings);

        if (replaceData || string.IsNullOrEmpty(target.Item.AirTime))
        {
            target.Item.AirTime = source.Item.AirTime;
        }

        if (replaceData || !target.Item.Status.HasValue)
        {
            target.Item.Status = source.Item.Status;
        }

        if (replaceData || target.Item.AirDays is null or { Length: 0 })
        {
            target.Item.AirDays = source.Item.AirDays;
        }
    }
}
