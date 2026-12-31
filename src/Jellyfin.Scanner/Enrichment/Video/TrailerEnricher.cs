using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Enrichment.Video;

/// <summary>
/// Enriches trailers, both those that belong to another item and those in a library of their own.
/// </summary>
internal sealed class TrailerEnricher : MetadataEnricher<Trailer, TrailerInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TrailerEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public TrailerEnricher(EnrichmentServices services)
        : base(services)
    {
    }

    /// <inheritdoc />
    protected override void MergeData(MetadataResult<Trailer> source, MetadataResult<Trailer> target, MetadataField[] lockedFields, bool replaceData, bool mergeMetadataSettings)
    {
        base.MergeData(source, target, lockedFields, replaceData, mergeMetadataSettings);

        target.Item.TrailerTypes = replaceData || target.Item.TrailerTypes.Length == 0
            ? source.Item.TrailerTypes
            : target.Item.TrailerTypes.Union(source.Item.TrailerTypes).ToArray();
    }
}
