using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.Manager;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Enriches playlists.
/// </summary>
internal sealed class PlaylistEnricher : MetadataEnricher<Playlist, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PlaylistEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public PlaylistEnricher(EnrichmentServices services)
        : base(services)
    {
    }

    /// <inheritdoc />
    protected override IReadOnlyList<BaseItem> GetChildren(Playlist item, EnrichmentRun run) => item.GetLinkedChildren();

    /// <inheritdoc />
    protected override ItemUpdateType UpdateFromChildren(Playlist item, IReadOnlyList<BaseItem> children)
        => ChildMetadata.UpdateGenres(item, children)
            | ChildMetadata.UpdateStudios(item, children)
            | ChildMetadata.UpdateOfficialRating(item, children);

    /// <inheritdoc />
    protected override void MergeData(MetadataResult<Playlist> source, MetadataResult<Playlist> target, MetadataField[] lockedFields, bool replaceData, bool mergeMetadataSettings)
    {
        base.MergeData(source, target, lockedFields, replaceData, mergeMetadataSettings);

        if (!mergeMetadataSettings)
        {
            return;
        }

        var sourceItem = source.Item;
        var targetItem = target.Item;
        targetItem.PlaylistMediaType = sourceItem.PlaylistMediaType;
        if (LinkedChildren.AreDefinedByFile(targetItem, FileSystem, ConfigurationManager.ApplicationPaths.DataPath))
        {
            targetItem.LinkedChildren = replaceData || targetItem.LinkedChildren.Length == 0
                ? sourceItem.LinkedChildren
                : LinkedChildren.Merge(sourceItem.LinkedChildren, targetItem.LinkedChildren);
        }

        targetItem.Shares = replaceData || targetItem.Shares.Count == 0
            ? sourceItem.Shares
            : sourceItem.Shares.Concat(targetItem.Shares).DistinctBy(s => s.UserId).ToArray();
    }
}
