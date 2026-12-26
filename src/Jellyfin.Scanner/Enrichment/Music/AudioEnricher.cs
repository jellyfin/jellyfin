using System;
using System.Linq;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Enrichment.Music;

/// <summary>
/// Enriches songs. Runs before the album, which takes its metadata from them.
/// </summary>
internal sealed class AudioEnricher : MetadataEnricher<Audio, SongInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AudioEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public AudioEnricher(EnrichmentServices services)
        : base(services)
    {
    }

    /// <inheritdoc />
    protected override void MergeData(MetadataResult<Audio> source, MetadataResult<Audio> target, MetadataField[] lockedFields, bool replaceData, bool mergeMetadataSettings)
    {
        base.MergeData(source, target, lockedFields, replaceData, mergeMetadataSettings);

        target.Item.Artists = replaceData || target.Item.Artists.Count == 0
            ? source.Item.Artists
            : target.Item.Artists.Union(source.Item.Artists, StringComparer.OrdinalIgnoreCase).ToArray();

        if (replaceData || string.IsNullOrEmpty(target.Item.Album))
        {
            target.Item.Album = source.Item.Album;
        }
    }
}
