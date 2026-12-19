using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Reads stored items for the planner. Every call is one query, whatever the number of items.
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
        return (distinctPaths.Count == 0 ? [] : _itemRepository.GetItemsByPath(distinctPaths)).ToLookup(i => i.Path, StringComparer.Ordinal);
    }

    /// <summary>
    /// Gets what is directly in a container.
    /// </summary>
    /// <param name="container">The container.</param>
    /// <returns>The items.</returns>
    public IReadOnlyList<BaseItem> GetChildren(BaseItem container)
        => Find(q => q.ParentId = container.Id).Concat(GetLooseEpisodes(container)).DistinctBy(i => i.Id).ToList();

    /// <summary>
    /// Gets the seasons and episodes of a series.
    /// </summary>
    /// <param name="seriesId">The ID of the series.</param>
    /// <returns>The seasons and episodes.</returns>
    public IReadOnlyList<BaseItem> GetOfSeries(Guid seriesId)
        => Find(q =>
        {
            q.ParentId = seriesId;
            q.Recursive = true;
            q.IncludeItemTypes = [BaseItemKind.Season, BaseItemKind.Episode];
        });

    /// <summary>
    /// Gets the IDs of what is directly in a container, without items that have no file, such as missing episodes.
    /// </summary>
    /// <param name="container">The container.</param>
    /// <returns>The IDs.</returns>
    public IEnumerable<Guid> GetChildIds(BaseItem container)
    {
        var query = CreateQuery();
        query.ParentId = container.Id;
        query.IsVirtualItem = false;
        return _libraryManager.GetItemIds(query).Concat(GetLooseEpisodes(container).Where(i => !i.IsVirtualItem).Select(i => i.Id));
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

    private static InternalItemsQuery CreateQuery()
        => new()
        {
            IncludeOwnedItems = true,
            IncludeAlternateVersions = true,
            GroupByPresentationUniqueKey = false,
            DtoOptions = new DtoOptions(true)
        };

    // The episodes of a season that has no folder are in the folder of the series.
    private IEnumerable<BaseItem> GetLooseEpisodes(BaseItem container)
        => container is Season && string.IsNullOrEmpty(container.Path)
            ? Find(q => q.ParentId = container.ParentId).OfType<Episode>().Where(e => e.SeasonId.Equals(container.Id))
            : [];

    private IReadOnlyList<BaseItem> Find(Action<InternalItemsQuery> configure)
    {
        var query = CreateQuery();
        configure(query);
        return _libraryManager.GetItemList(query);
    }
}
