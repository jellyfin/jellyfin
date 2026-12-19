using System;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Enrichment;

/// <summary>
/// Gets the item to enrich. Stage 2.5 describes a file as it is on disk, so for a known file everything else that is
/// stored about it, such as earlier metadata and what the user edited, has to be added.
/// </summary>
internal sealed class StoredItemLoader
{
    private readonly ILibraryManager _libraryManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="StoredItemLoader"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    public StoredItemLoader(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    /// <summary>
    /// Gets the item to enrich.
    /// </summary>
    /// <typeparam name="T">The type of the item.</typeparam>
    /// <param name="source">The identified item.</param>
    /// <returns>The item, and whether what was found on disk differs from what is stored.</returns>
    public (T Item, ItemUpdateType Changes) Load<T>(IdentifiedItem source)
        where T : BaseItem
    {
        var found = (T)source.Item;

        // Stage 2.5 already loads known containers.
        if (source.File is null || source.ExistingItemId is not { } id)
        {
            return (found, ItemUpdateType.None);
        }

        // Not GetItemById, which returns the instance that the rest of the server uses at the same time.
        var query = new InternalItemsQuery
        {
            ItemIds = [id],
            IncludeOwnedItems = true,
            IncludeAlternateVersions = true,
            GroupByPresentationUniqueKey = false,
            DtoOptions = new DtoOptions(true)
        };

        // The file can be something else than before, for example if the type of the library was changed.
        return _libraryManager.GetItemList(query) is [T stored, ..] && stored.GetType() == found.GetType()
            ? (stored, Update(stored, found))
            : (found, ItemUpdateType.MetadataImport);
    }

    /// <summary>
    /// Updates a stored item with what was found on disk.
    /// </summary>
    /// <param name="stored">The stored item.</param>
    /// <param name="found">The item as it is on disk.</param>
    /// <returns>What differed.</returns>
    public static ItemUpdateType Update(BaseItem stored, BaseItem found)
    {
        var changes = stored.UpdateFromResolvedItem(found);

        changes |= Update(stored.Path, found.Path, v => stored.Path = v);
        changes |= Update(stored.ParentId, found.ParentId, v => stored.ParentId = v);

        // The owner can still be unknown, because it is found after its extra.
        if (!found.OwnerId.Equals(default))
        {
            changes |= Update(stored.OwnerId, found.OwnerId, v => stored.OwnerId = v);
        }

        return changes;
    }

    private static ItemUpdateType Update<T>(T stored, T found, Action<T> setValue)
    {
        if (Equals(stored, found))
        {
            return ItemUpdateType.None;
        }

        setValue(found);
        return ItemUpdateType.MetadataImport;
    }
}
