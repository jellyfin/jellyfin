using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Reads stored items. Every call is one query, whatever the number of items.
/// </summary>
/// <remarks>
/// The items are new objects and not those in the cache of the library manager, which the rest of the server uses.
/// </remarks>
internal sealed class StoredItems
{
    private readonly ILibraryManager _libraryManager;
    private readonly IItemRepository _itemRepository;

    /// <summary>
    /// Initializes a new instance of the <see cref="StoredItems"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="itemRepository">The item repository.</param>
    public StoredItems(ILibraryManager libraryManager, IItemRepository itemRepository)
    {
        _libraryManager = libraryManager;
        _itemRepository = itemRepository;
    }

    /// <summary>
    /// Gets items by their IDs.
    /// </summary>
    /// <param name="ids">The IDs.</param>
    /// <returns>Those that exist, by ID.</returns>
    public Dictionary<Guid, BaseItem> GetByIds(IEnumerable<Guid> ids)
    {
        var distinctIds = ids.Where(id => !id.Equals(Guid.Empty)).Distinct().ToArray();
        return distinctIds.Length == 0
            ? []
            : Find(q => q.ItemIds = distinctIds).DistinctBy(i => i.Id).ToDictionary(i => i.Id);
    }

    /// <summary>
    /// Checks which items exist.
    /// </summary>
    /// <param name="ids">The IDs.</param>
    /// <returns>The IDs of those that do.</returns>
    public HashSet<Guid> GetExistingIds(IEnumerable<Guid> ids)
    {
        var query = CreateQuery();
        query.ItemIds = ids.Distinct().ToArray();
        return query.ItemIds.Length == 0 ? [] : _libraryManager.GetItemIds(query).ToHashSet();
    }

    /// <summary>
    /// Gets items by their paths.
    /// </summary>
    /// <param name="paths">The paths.</param>
    /// <returns>The items, by path.</returns>
    public ILookup<string, BaseItem> GetByPaths(IEnumerable<string?> paths)
    {
        var distinctPaths = paths.Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).Distinct().ToList();
        return (distinctPaths.Count == 0 ? [] : _itemRepository.GetItemsByPath(distinctPaths)).ToLookup(i => i.Path, IdentityKey.PathComparer);
    }

    /// <summary>
    /// Gets items and everything they are in, with one query for each level.
    /// </summary>
    /// <param name="ids">The IDs.</param>
    /// <returns>The items and their parents, by ID.</returns>
    public Dictionary<Guid, BaseItem> GetWithParents(IEnumerable<Guid> ids)
    {
        var result = new Dictionary<Guid, BaseItem>();
        for (var level = GetByIds(ids); level.Count > 0; level = GetByIds(level.Values.Select(i => i.ParentId).Where(id => !result.ContainsKey(id)).ToList()))
        {
            foreach (var (id, item) in level)
            {
                result[id] = item;
            }
        }

        return result;
    }

    /// <summary>
    /// Gets where everything is that is directly in some containers.
    /// </summary>
    /// <param name="containers">The containers.</param>
    /// <returns>The items, by the ID of the container.</returns>
    public ILookup<Guid, KnownItem> GetKnownChildren(IEnumerable<BaseItem> containers)
    {
        var byId = containers.DistinctBy(c => c.Id).ToDictionary(c => c.Id);
        var children = _itemRepository.GetKnownChildren(byId.Keys.ToList());
        return children.Where(c => byId.ContainsKey(c.ParentId)).Select(c => (Id: c.ParentId, Child: c))
            .Concat(children.Where(IsLooseEpisode).Select(c => (Id: c.SeasonId, Child: c)))
            .ToLookup(c => c.Id, c => c.Child);

        // An episode does not have to be in the folder of its season. It can be in that of the series, or in any other if the series
        // has none either.
        bool IsLooseEpisode(KnownItem item)
            => byId.GetValueOrDefault(item.SeasonId) is Season season
                && !item.ParentId.Equals(season.Id)
                && item.Type == typeof(Episode).FullName;
    }

    /// <summary>
    /// Gets what is directly in some containers.
    /// </summary>
    /// <param name="containers">The containers.</param>
    /// <returns>The items, by the ID of the container.</returns>
    public ILookup<Guid, BaseItem> GetChildren(IEnumerable<BaseItem> containers)
    {
        var children = GetKnownChildren(containers);
        var items = GetByIds(children.SelectMany(c => c).Select(c => c.ItemId));
        return children
            .SelectMany(g => g.Where(c => items.ContainsKey(c.ItemId)).Select(c => (Id: g.Key, Child: items[c.ItemId])))
            .ToLookup(c => c.Id, c => c.Child);
    }

    /// <summary>
    /// Gets what is directly in some folders, as <see cref="Folder.Children"/> does. Artists and albums also get what is in the folders
    /// in them, because they sum up all of it.
    /// </summary>
    /// <param name="folders">The folders.</param>
    /// <returns>The items, by the ID of the folder.</returns>
    public ILookup<Guid, BaseItem> GetFolderContents(IReadOnlyCollection<BaseItem> folders)
    {
        var ids = folders.Select(f => f.Id).ToHashSet();
        var itemIds = _itemRepository.GetKnownChildren(ids.ToList()).Where(c => ids.Contains(c.ParentId)).Select(c => c.ItemId).Distinct().ToArray();
        var found = itemIds.Length == 0
            ? []
            : Find(q =>
            {
                q.ItemIds = itemIds;
                q.IncludeOwnedItems = false;
                q.IncludeAlternateVersions = false;
            });
        var children = found.ToLookup(i => i.ParentId);

        var subfolders = folders.Where(f => f is MusicArtist or MusicAlbum).SelectMany(f => children[f.Id]).OfType<Folder>().ToList();
        if (subfolders.Count > 0)
        {
            var contents = GetFolderContents(subfolders);
            foreach (var subfolder in subfolders)
            {
                subfolder.Children = contents[subfolder.Id].ToList();
            }
        }

        return children;
    }

    /// <summary>
    /// Gets the episodes of some series, without the other versions of an episode.
    /// </summary>
    /// <param name="seriesIds">The IDs of the series.</param>
    /// <returns>The episodes, by the ID of the series.</returns>
    public ILookup<Guid, BaseItem> GetEpisodes(IEnumerable<Guid> seriesIds)
        => GetOfSeries(seriesIds, false).SelectMany(g => g.OfType<Episode>().Select(e => (Id: g.Key, Episode: e))).ToLookup(e => e.Id, e => (BaseItem)e.Episode);

    /// <summary>
    /// Gets the seasons and episodes of some series.
    /// </summary>
    /// <param name="seriesIds">The IDs of the series.</param>
    /// <param name="includeOwned">Whether to include items that belong to another one, such as versions.</param>
    /// <returns>The seasons and episodes, by the ID of the series.</returns>
    public ILookup<Guid, BaseItem> GetOfSeries(IEnumerable<Guid> seriesIds, bool includeOwned = true)
    {
        var ids = seriesIds.Where(id => !id.Equals(Guid.Empty)).Distinct().ToArray();
        IReadOnlyList<BaseItem> items = ids.Length == 0
            ? []
            : Find(q =>
            {
                q.AncestorIds = ids;
                q.IncludeOwnedItems = includeOwned;
                q.IncludeAlternateVersions = includeOwned;
                q.IncludeItemTypes = [BaseItemKind.Season, BaseItemKind.Episode];
            });
        var seasons = items.OfType<Season>().DistinctBy(s => s.Id).ToDictionary(s => s.Id);

        return items.ToLookup(GetSeriesId);

        // Where they are is more certain than what they say themselves.
        Guid GetSeriesId(BaseItem item)
        {
            if (ids.Contains(item.ParentId))
            {
                return item.ParentId;
            }

            return seasons.GetValueOrDefault(item.ParentId)?.ParentId is { } parentId && ids.Contains(parentId)
                ? parentId
                : ((IHasSeries)item).SeriesId;
        }
    }

    /// <summary>
    /// Gets the extras, additional parts and local versions of items.
    /// </summary>
    /// <param name="ownerIds">The IDs of the items.</param>
    /// <returns>What they own.</returns>
    public IReadOnlyList<BaseItem> GetOwned(IEnumerable<Guid> ownerIds)
    {
        var ids = ownerIds.Distinct().ToArray();
        return ids.Length == 0 ? [] : Find(q => q.OwnerIds = ids);
    }

    /// <summary>
    /// Gets the items of a library that have one of some provider IDs.
    /// </summary>
    /// <param name="libraryId">The ID of the library.</param>
    /// <param name="type">The type of the items.</param>
    /// <param name="providerIds">The IDs by provider.</param>
    /// <returns>The items.</returns>
    public IReadOnlyList<BaseItem> GetByProviderIds(Guid libraryId, Type type, Dictionary<string, string[]> providerIds)
        => Find(q =>
        {
            q.ParentId = libraryId;
            q.Recursive = true;
            q.HasAnyProviderIds = providerIds;
        })
            .Where(i => i.GetType() == type)
            .ToList();

    /// <summary>
    /// Gets which of some names items still have.
    /// </summary>
    /// <param name="kind">What the names stand for.</param>
    /// <param name="names">The names.</param>
    /// <returns>Those that are used, as the items spell them.</returns>
    public IReadOnlyList<string> GetUsedNames(BaseItemKind kind, IReadOnlyCollection<string> names) => _itemRepository.GetUsedNames(kind, names);

    /// <summary>
    /// Gets the items for names, such as genres, whose metadata nobody has looked for yet.
    /// </summary>
    /// <param name="types">The types of the items.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The IDs.</returns>
    public Task<IReadOnlyList<Guid>> GetNeverRefreshedNamesAsync(IReadOnlyCollection<BaseItemKind> types, CancellationToken cancellationToken)
        => _itemRepository.GetNeverRefreshedNamesAsync(types, cancellationToken);

    private static InternalItemsQuery CreateQuery()
        => new()
        {
            IncludeOwnedItems = true,
            IncludeAlternateVersions = true,
            GroupByPresentationUniqueKey = false,
            DtoOptions = new DtoOptions(true)
        };

    private IReadOnlyList<BaseItem> Find(Action<InternalItemsQuery> configure)
    {
        var query = CreateQuery();
        configure(query);
        return _libraryManager.GetItemList(query);
    }
}
