using System.Collections.Generic;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Providers.Manager;

namespace Jellyfin.Scanner.Enrichment.Music;

/// <summary>
/// Enriches artists, both those with a folder and those that only songs name. Runs after the songs and albums.
/// </summary>
internal sealed class MusicArtistEnricher : MetadataEnricher<MusicArtist, ArtistInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MusicArtistEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public MusicArtistEnricher(EnrichmentServices services)
        : base(services)
    {
    }

    /// <inheritdoc />
    protected override IReadOnlyList<BaseItem> GetChildren(MusicArtist item, EnrichmentRun run)
        => item.IsAccessedByName
            ? item.GetTaggedItems(new InternalItemsQuery { Recursive = true, IsFolder = false })
            : item.GetRecursiveChildren(i => i is IHasArtist && !i.IsFolder);

    /// <inheritdoc />
    protected override ItemUpdateType UpdateFromChildren(MusicArtist item, IReadOnlyList<BaseItem> children)
        => ChildMetadata.UpdateGenres(item, children);
}
