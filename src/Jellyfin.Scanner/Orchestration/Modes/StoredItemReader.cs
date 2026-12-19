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

        var containers = new List<ScanItem>();
        var items = new List<ScanItem>();
        foreach (var item in loaded.Values)
        {
            var isContainer = IsContainer(item);
            var source = new IdentifiedItem
            {
                Item = item,
                Container = isContainer ? CreateContainer(item, GetParent(item, loaded)) : null,
                Containers = GetContainers(item, loaded),
                ExistingItemId = item.Id
            };
            (isContainer ? containers : items).Add(new ScanItem(source, getContext(item)));
        }

        return (containers, items);
    }

    /// <summary>
    /// Adds the IDs of everything in the items.
    /// </summary>
    /// <param name="ids">The IDs of the items.</param>
    /// <returns>The IDs of the items and of what is in them.</returns>
    public IReadOnlyCollection<Guid> AddDescendants(IEnumerable<Guid> ids)
    {
        var result = new HashSet<Guid>();
        foreach (var id in ids)
        {
            if (id.Equals(Guid.Empty) || !result.Add(id) || _libraryManager.GetItemById(id) is not Folder folder || folder is Playlist)
            {
                continue;
            }

            if (folder is MusicArtist { IsAccessedByName: true })
            {
                var albums = _libraryManager.GetItemIds(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.MusicAlbum], ArtistIds = [id] });
                result.UnionWith(albums);
                result.UnionWith(albums.Select(a => _libraryManager.GetItemById(a)).OfType<Folder>().SelectMany(GetDescendants));
            }
            else
            {
                result.UnionWith(GetDescendants(folder));
            }
        }

        // Versions and parts come with their primary one in Stage 4.
        result.UnionWith(_storedItems.GetOwned(result).Where(i => i.ExtraType is not null).Select(i => i.Id).ToList());
        return result;
    }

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

    private IReadOnlyList<Guid> GetDescendants(Folder folder)
        => _libraryManager.GetItemIds(new InternalItemsQuery { AncestorIds = folder.GetIdsForAncestorQuery().ToArray(), Recursive = true, IsVirtualItem = false, GroupByPresentationUniqueKey = false });

    private List<ContainerInfo> GetContainers(BaseItem item, Dictionary<Guid, BaseItem> loaded)
    {
        var containers = new List<BaseItem>();
        for (var parent = GetParent(item, loaded); parent is not null; parent = GetParent(parent, loaded))
        {
            containers.Insert(0, parent);
        }

        // The season of an episode without a season folder is not its parent.
        if (item is Episode episode && !containers.Exists(c => c is Season) && Get(episode.SeasonId, loaded) is Season season)
        {
            containers.Add(season);
        }

        return containers.ConvertAll(c => CreateContainer(c, GetParent(c, loaded)));
    }

    private BaseItem? GetParent(BaseItem item, Dictionary<Guid, BaseItem> loaded)
        => Get(item.ParentId, loaded) is { } parent && IsContainer(parent) && !IsLibraryFolder(parent) ? parent : null;

    // What is refreshed in the same scan comes first, because the stored one gets outdated.
    private BaseItem? Get(Guid id, Dictionary<Guid, BaseItem> loaded)
        => id.Equals(Guid.Empty) ? null : loaded.GetValueOrDefault(id) ?? _libraryManager.GetItemById(id);
}
