using System;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Enrichment.Video;

/// <summary>
/// Enriches music videos.
/// </summary>
internal sealed class MusicVideoEnricher : MetadataEnricher<MusicVideo, MusicVideoInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MusicVideoEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public MusicVideoEnricher(EnrichmentServices services)
        : base(services)
    {
    }

    /// <inheritdoc />
    protected override void MergeData(MetadataResult<MusicVideo> source, MetadataResult<MusicVideo> target, MetadataField[] lockedFields, bool replaceData, bool mergeMetadataSettings)
    {
        base.MergeData(source, target, lockedFields, replaceData, mergeMetadataSettings);

        if (replaceData || string.IsNullOrEmpty(target.Item.Album))
        {
            target.Item.Album = source.Item.Album;
        }

        target.Item.Artists = replaceData || target.Item.Artists.Count == 0
            ? source.Item.Artists
            : target.Item.Artists.Union(source.Item.Artists, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
