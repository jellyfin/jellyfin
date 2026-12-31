using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Enriches audio books.
/// </summary>
internal sealed class AudioBookEnricher : MetadataEnricher<AudioBook, SongInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AudioBookEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public AudioBookEnricher(EnrichmentServices services)
        : base(services)
    {
    }

    /// <inheritdoc />
    protected override void MergeData(MetadataResult<AudioBook> source, MetadataResult<AudioBook> target, MetadataField[] lockedFields, bool replaceData, bool mergeMetadataSettings)
    {
        base.MergeData(source, target, lockedFields, replaceData, mergeMetadataSettings);

        if (replaceData || target.Item.Artists.Count == 0)
        {
            target.Item.Artists = source.Item.Artists;
        }

        if (replaceData || string.IsNullOrEmpty(target.Item.Album))
        {
            target.Item.Album = source.Item.Album;
        }
    }
}
