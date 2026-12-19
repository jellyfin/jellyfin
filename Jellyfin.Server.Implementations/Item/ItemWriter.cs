#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using BaseItemDto = MediaBrowser.Controller.Entities.BaseItem;

namespace Jellyfin.Server.Implementations.Item;

/// <summary>
/// Inserts and updates items with what is part of them: provider IDs, images, locked fields, item values, ancestors and
/// links to other items.
/// </summary>
/// <remarks>
/// The number of queries does not depend on the number of items.
/// </remarks>
internal sealed class ItemWriter
{
    private readonly JellyfinDbContext _context;
    private readonly IServerApplicationHost _appHost;
    private readonly LinkedChildWriter _linkedChildren;

    /// <summary>
    /// Initializes a new instance of the <see cref="ItemWriter"/> class.
    /// </summary>
    /// <param name="context">The database context. The caller owns the transaction.</param>
    /// <param name="appHost">The application host.</param>
    /// <param name="logger">The logger.</param>
    public ItemWriter(JellyfinDbContext context, IServerApplicationHost appHost, ILogger logger)
    {
        _context = context;
        _appHost = appHost;
        _linkedChildren = new LinkedChildWriter(context, logger);
    }

    /// <summary>
    /// Saves items.
    /// </summary>
    /// <param name="rows">The items, each of them once.</param>
    /// <returns>The IDs of the local versions that the saved videos no longer have. They are still stored.</returns>
    public IReadOnlyList<Guid> Save(IReadOnlyList<ItemRow> rows)
    {
        var ids = rows.Select(r => r.Item.Id).ToArray();
        var existingIds = _context.BaseItems.WhereOneOrMany(ids, e => e.Id).Select(e => e.Id).ToHashSet();

        AddItems(rows, existingIds);
        var droppedValueIds = AddItemValues(rows, ids);
        AddAncestors(rows);

        // Owned rows of updated items are rewritten wholesale; cleared in one statement per table.
        if (existingIds.Count > 0)
        {
            var updatedIds = existingIds.ToArray();
            _context.BaseItemProviders.WhereOneOrMany(updatedIds, e => e.ItemId).ExecuteDelete();
            _context.BaseItemImageInfos.WhereOneOrMany(updatedIds, e => e.ItemId).ExecuteDelete();
            _context.BaseItemMetadataFields.WhereOneOrMany(updatedIds, e => e.ItemId).ExecuteDelete();
        }

        _context.SaveChanges();
        if (droppedValueIds.Length > 0)
        {
            // Otherwise a genre or an artist that nothing uses any more would stay known.
            _context.ItemValues.WhereOneOrMany(droppedValueIds, e => e.ItemValueId).Where(e => !e.BaseItemsMap!.Any()).ExecuteDelete();
        }

        return _linkedChildren.Save(rows.Select(r => r.Item).ToList());
    }

    private static List<(ItemValueType Type, string Value)> GetItemValues(ItemRow row)
    {
        var item = row.Item;
        var list = new List<(ItemValueType, string)>();

        if (item is IHasArtist hasArtist)
        {
            list.AddRange(hasArtist.Artists.Select(i => (ItemValueType.Artist, i)));
        }

        if (item is IHasAlbumArtist hasAlbumArtist)
        {
            list.AddRange(hasAlbumArtist.AlbumArtists.Select(i => (ItemValueType.AlbumArtist, i)));
        }

        list.AddRange(item.Genres.Select(i => (ItemValueType.Genre, i)));
        list.AddRange(item.Studios.Select(i => (ItemValueType.Studios, i)));
        list.AddRange(item.Tags.Select(i => (ItemValueType.Tags, i)));

        list.AddRange(row.InheritedTags.Select(i => (ItemValueType.InheritedTags, i)));

        list.RemoveAll(i => string.IsNullOrWhiteSpace(i.Item2));

        return list;
    }

    private void AddItems(IReadOnlyList<ItemRow> rows, HashSet<Guid> existingIds)
    {
        foreach (var row in rows)
        {
            var entity = BaseItemMapper.Map(row.Item, _appHost);
            entity.TopParentId = row.TopParentId;

            if (!existingIds.Contains(entity.Id))
            {
                _context.BaseItems.Add(entity);
                continue;
            }

            if (entity.Images is { Count: > 0 })
            {
                _context.BaseItemImageInfos.AddRange(entity.Images);
            }

            if (entity.LockedFields is { Count: > 0 })
            {
                _context.BaseItemMetadataFields.AddRange(entity.LockedFields);
            }

            _context.BaseItems.Attach(entity).State = EntityState.Modified;
        }
    }

    private Guid[] AddItemValues(IReadOnlyList<ItemRow> rows, Guid[] ids)
    {
        var valuesByItem = rows.Select(r => (r.Item.Id, Values: GetItemValues(r))).ToArray();
        var allValues = valuesByItem.SelectMany(f => f.Values).ToHashSet();

        var types = allValues.Select(e => e.Type).Distinct().ToArray();
        var values = allValues.Select(e => e.Value).Distinct().ToArray();
        var store = _context.ItemValues
            .WhereOneOrMany(types, e => e.Type)
            .WhereOneOrMany(values, e => e.Value)
            .AsEnumerable()
            .Where(e => allValues.Contains((e.Type, e.Value)))
            .ToDictionary(e => (e.Type, e.Value));

        foreach (var value in allValues.Where(v => !store.ContainsKey(v)).ToArray())
        {
            var entity = new ItemValue
            {
                CleanValue = value.Value.GetCleanValue(),
                ItemValueId = Guid.NewGuid(),
                Type = value.Type,
                Value = value.Value
            };
            _context.ItemValues.Add(entity);
            store.Add(value, entity);
        }

        var storedMaps = _context.ItemValuesMap.WhereOneOrMany(ids, e => e.ItemId).ToDictionary(e => (e.ItemId, e.ItemValueId));
        foreach (var (itemId, itemValues) in valuesByItem)
        {
            foreach (var valueId in itemValues.Select(v => store[v].ItemValueId).Distinct())
            {
                if (!storedMaps.Remove((itemId, valueId)))
                {
                    _context.ItemValuesMap.Add(new ItemValueMap
                    {
                        Item = null!,
                        ItemId = itemId,
                        ItemValue = null!,
                        ItemValueId = valueId
                    });
                }
            }
        }

        _context.ItemValuesMap.RemoveRange(storedMaps.Values);
        return storedMaps.Values.Select(m => m.ItemValueId).Distinct().ToArray();
    }

    private void AddAncestors(IReadOnlyList<ItemRow> rows)
    {
        var rowsWithAncestors = rows.Where(r => r.AncestorIds is not null).ToList();
        if (rowsWithAncestors.Count == 0)
        {
            return;
        }

        var itemIds = rowsWithAncestors.Select(r => r.Item.Id).ToList();
        var stored = _context.AncestorIds.WhereOneOrMany(itemIds, e => e.ItemId).ToDictionary(e => (e.ItemId, e.ParentItemId));

        // An ancestor can be one of the items that are saved here.
        var requestedIds = rowsWithAncestors.SelectMany(r => r.AncestorIds!).Distinct().ToList();
        var validIds = _context.BaseItems.WhereOneOrMany(requestedIds, e => e.Id).Select(e => e.Id).ToHashSet();
        validIds.UnionWith(rows.Select(r => r.Item.Id));

        foreach (var row in rowsWithAncestors)
        {
            foreach (var ancestorId in row.AncestorIds!.Distinct().Where(validIds.Contains))
            {
                if (!stored.Remove((row.Item.Id, ancestorId)))
                {
                    _context.AncestorIds.Add(new AncestorId
                    {
                        ParentItemId = ancestorId,
                        ItemId = row.Item.Id,
                        Item = null!,
                        ParentItem = null!
                    });
                }
            }
        }

        _context.AncestorIds.RemoveRange(stored.Values);
    }
}
