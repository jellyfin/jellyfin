using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Aggregation.Stored;
using Jellyfin.Scanner.Orchestration.Pipeline;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Modes;

/// <summary>
/// Loads stored items, for a scan that does not look for them on disk.
/// </summary>
internal sealed class StoredItemReader
{
    private readonly ILibraryManager _libraryManager;
    private readonly StoredItems _storedItems;

    /// <summary>
    /// Initializes a new instance of the <see cref="StoredItemReader"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="storedItems">The stored items.</param>
    public StoredItemReader(ILibraryManager libraryManager, StoredItems storedItems)
    {
        _libraryManager = libraryManager;
        _storedItems = storedItems;
    }

    /// <summary>
    /// Loads items.
    /// </summary>
    /// <param name="ids">The IDs.</param>
    /// <param name="getContext">Gets the context for an item.</param>
    /// <returns>The containers and the other items. Those that do not exist are left out.</returns>
    public (List<ScanItem> Containers, List<ScanItem> Items) Read(IEnumerable<Guid> ids, Func<BaseItem, ScanContext> getContext)
    {
        // Libraries and their root folders have no metadata of their own.
        var loaded = _storedItems.GetByIds(ids)
            .Where(i => !StoredItemDescriber.IsLibraryFolder(i.Value))
            .ToDictionary(i => i.Key, i => i.Value);

        // What the items are in, if it is not refreshed itself.
        var parents = _storedItems.GetWithParents(
            loaded.Values
                .SelectMany(StoredItemDescriber.GetParentIds)
                .Where(id => !loaded.ContainsKey(id)));
        foreach (var (id, item) in loaded)
        {
            parents[id] = item;
        }

        var containers = new List<ScanItem>();
        var items = new List<ScanItem>();
        foreach (var item in loaded.Values)
        {
            var source = StoredItemDescriber.Describe(item, parents);
            (source.IsContainer ? containers : items).Add(new ScanItem(source, getContext(item)));
        }

        return (containers, items);
    }

    /// <summary>
    /// Describes one item. Unlike <see cref="Read"/>, this keeps the instance, and it can be a library or a view.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>The description.</returns>
    public IdentifiedItem Describe(BaseItem item)
        => StoredItemDescriber.Describe(item, _storedItems.GetWithParents(StoredItemDescriber.GetParentIds(item).Where(id => !id.Equals(Guid.Empty))));

    /// <summary>
    /// Adds the IDs of everything in the items.
    /// </summary>
    /// <param name="ids">The IDs of the items.</param>
    /// <returns>The IDs of the items and of what is in them.</returns>
    public IReadOnlyCollection<Guid> AddDescendants(IEnumerable<Guid> ids)
    {
        var result = new HashSet<Guid>();
        var folderIds = new HashSet<Guid>();
        foreach (var id in ids)
        {
            if (id.Equals(Guid.Empty) || !result.Add(id) || _libraryManager.GetItemById(id) is not Folder folder || folder is Playlist)
            {
                continue;
            }

            if (GetAlbums(folder) is { } albums)
            {
                result.UnionWith(albums);
                folderIds.UnionWith(albums);
            }
            else
            {
                folderIds.UnionWith(folder.GetIdsForAncestorQuery());

                // What is in a folder inside that of another library is only linked to the other one.
                folderIds.UnionWith((folder as CollectionFolder)?.PhysicalFolderIds ?? []);
            }
        }

        if (folderIds.Count > 0)
        {
            result.UnionWith(_libraryManager.GetItemIds(new InternalItemsQuery { AncestorIds = folderIds.ToArray(), Recursive = true, IsVirtualItem = false, GroupByPresentationUniqueKey = false }));
        }

        // Versions and parts come with their primary one in Stages 3 and 4.
        result.UnionWith(_storedItems.GetOwned(result).Where(i => i.ExtraType is not null).Select(i => i.Id).ToList());
        return result;
    }

    /// <summary>
    /// Adds the albums of the artists without a folder, which a refresh of them includes. Albums are in other folders, of any
    /// library. Everything else that a refresh includes is in the items themselves.
    /// </summary>
    /// <param name="ids">The IDs of the items.</param>
    /// <returns>The IDs of the items and of the albums.</returns>
    public IReadOnlyCollection<Guid> AddAlbums(IEnumerable<Guid> ids)
    {
        var result = new HashSet<Guid>();
        foreach (var id in ids)
        {
            if (!id.Equals(Guid.Empty) && result.Add(id) && _libraryManager.GetItemById(id) is { } item && GetAlbums(item) is { } albums)
            {
                result.UnionWith(albums);
            }
        }

        return result;
    }

    // An artist without a folder is the artist of albums in folders of their own.
    private IReadOnlyList<Guid>? GetAlbums(BaseItem item)
        => item is MusicArtist { IsAccessedByName: true }
            ? _libraryManager.GetItemIds(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.MusicAlbum], ArtistIds = [item.Id] })
            : null;
}
