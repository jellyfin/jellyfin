using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.Manager;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Enriches box sets.
/// </summary>
internal sealed class BoxSetEnricher : MetadataEnricher<BoxSet, BoxSetInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BoxSetEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public BoxSetEnricher(EnrichmentServices services)
        : base(services)
    {
    }

    /// <inheritdoc />
    protected override IReadOnlyList<BaseItem> GetChildren(BoxSet item, EnrichmentRun run) => item.GetLinkedChildren();

    /// <inheritdoc />
    protected override ItemUpdateType UpdateFromChildren(BoxSet item, IReadOnlyList<BaseItem> children)
        => ChildMetadata.UpdatePremiereDate(item, children)
            | ChildMetadata.UpdateGenres(item, children)
            | ChildMetadata.UpdateStudios(item, children)
            | ChildMetadata.UpdateOfficialRating(item, children);

    /// <inheritdoc />
    protected override ItemUpdateType UpdateDerivedValues(BoxSet item, EnrichmentRun run)
    {
        var changes = base.UpdateDerivedValues(item, run);
        var libraryFolderIds = item.GetLibraryFolderIds();
        if (item.LibraryFolderIds is null || !libraryFolderIds.SequenceEqual(item.LibraryFolderIds))
        {
            item.LibraryFolderIds = libraryFolderIds;
            changes |= ItemUpdateType.MetadataImport;
        }

        return changes;
    }

    /// <inheritdoc />
    protected override void MergeData(MetadataResult<BoxSet> source, MetadataResult<BoxSet> target, MetadataField[] lockedFields, bool replaceData, bool mergeMetadataSettings)
    {
        base.MergeData(source, target, lockedFields, replaceData, mergeMetadataSettings);

        if (mergeMetadataSettings && LinkedChildren.AreDefinedByFile(target.Item, FileSystem, ConfigurationManager.ApplicationPaths.DataPath))
        {
            target.Item.LinkedChildren = LinkedChildren.Merge(source.Item.LinkedChildren, target.Item.LinkedChildren);
        }
    }
}
