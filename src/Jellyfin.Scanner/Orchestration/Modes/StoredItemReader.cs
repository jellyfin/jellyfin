using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Orchestration.Pipeline;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Modes;

/// <summary>
/// Loads stored items in the form in which Stage 2.5 describes what it finds on disk.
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
            .Where(i => !IsLibraryFolder(i.Value))
            .ToDictionary(i => i.Key, i => i.Value);

        // What the items are in, if it is not refreshed itself.
        var parents = _storedItems.GetWithParents(
            loaded.Values
                .SelectMany(GetParentIds)
                .Where(id => !loaded.ContainsKey(id)));
        foreach (var (id, item) in loaded)
        {
            parents[id] = item;
        }

        var containers = new List<ScanItem>();
        var items = new List<ScanItem>();
        foreach (var item in loaded.Values)
        {
            var source = Describe(item, parents);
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
        => Describe(item, _storedItems.GetWithParents(GetParentIds(item).Where(id => !id.Equals(Guid.Empty))));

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

    private static Guid[] GetParentIds(BaseItem item) => item is Episode episode ? [item.ParentId, episode.SeasonId] : [item.ParentId];

    private static IdentifiedItem Describe(BaseItem item, Dictionary<Guid, BaseItem> parents)
        => new()
        {
            Item = item,
            Container = IsContainer(item) ? CreateContainer(item, GetParent(item, parents)) : null,
            Containers = GetContainers(item, parents),
            ExistingItemId = item.Id
        };

    private static bool IsLibraryFolder(BaseItem item) => item is AggregateFolder or UserRootFolder or ICollectionFolder || (item.GetType() == typeof(Folder) && item.IsTopParent);

    private static bool IsContainer(BaseItem item) => item is Folder and not Playlist;

    private static ContainerInfo CreateContainer(BaseItem item, BaseItem? parent)
    {
        var kind = GetKind(item);
        return new ContainerInfo
        {
            Key = CreateKey(item, kind),
            ParentKey = parent is null ? null : CreateKey(parent, GetKind(parent)),
            Item = item,
            ExistingItemId = item.Id
        };
    }

    private static ContainerKey CreateKey(BaseItem item, ContainerKind kind)
        => string.IsNullOrEmpty(item.Path) ? ContainerKey.FromNames(kind, item.Id.ToString("N", CultureInfo.InvariantCulture)) : ContainerKey.FromPath(kind, item.Path);

    private static ContainerKind GetKind(BaseItem item)
        => item switch
        {
            Series => ContainerKind.Series,
            Season => ContainerKind.Season,
            MusicArtist => ContainerKind.MusicArtist,
            MusicAlbum => ContainerKind.MusicAlbum,
            BoxSet => ContainerKind.BoxSet,
            PhotoAlbum => ContainerKind.PhotoAlbum,
            _ => ContainerKind.Folder
        };

    private static List<ContainerInfo> GetContainers(BaseItem item, Dictionary<Guid, BaseItem> stored)
    {
        var containers = new List<BaseItem>();
        for (var parent = GetParent(item, stored); parent is not null; parent = GetParent(parent, stored))
        {
            containers.Insert(0, parent);
        }

        // The season of an episode without a season folder is not its parent, and neither is a series without a folder.
        if (item is Episode episode && !containers.Exists(c => c is Season) && stored.GetValueOrDefault(episode.SeasonId) is Season season)
        {
            if (!containers.Exists(c => c is Series) && GetParent(season, stored) is Series series)
            {
                containers.Add(series);
            }

            containers.Add(season);
        }

        return containers.ConvertAll(c => CreateContainer(c, GetParent(c, stored)));
    }

    private static BaseItem? GetParent(BaseItem item, Dictionary<Guid, BaseItem> stored)
        => stored.GetValueOrDefault(item.ParentId) is { } parent && IsContainer(parent) && !IsLibraryFolder(parent) ? parent : null;

    // An artist without a folder is the artist of albums in folders of their own.
    private IReadOnlyList<Guid>? GetAlbums(BaseItem item)
        => item is MusicArtist { IsAccessedByName: true }
            ? _libraryManager.GetItemIds(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.MusicAlbum], ArtistIds = [item.Id] })
            : null;
}
