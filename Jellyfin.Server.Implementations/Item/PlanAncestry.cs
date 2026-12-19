#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Server.Implementations.Item;

/// <summary>
/// Works out what the items of a plan take from the items above them, which can be part of the plan or stored already.
/// </summary>
/// <remarks>
/// The entities would ask the library manager for every parent of every item, so this reads what is needed at once.
/// </remarks>
internal sealed class PlanAncestry
{
    private readonly Dictionary<Guid, PersistenceOperation> _operations;
    private readonly Dictionary<Guid, Node> _nodes;
    private readonly HashSet<Guid> _libraryIds;
    private readonly HashSet<Guid> _rootIds;
    private readonly IReadOnlyList<Guid> _planLibraryIds;

    private PlanAncestry(Dictionary<Guid, PersistenceOperation> operations, Dictionary<Guid, Node> nodes, HashSet<Guid> libraryIds, HashSet<Guid> rootIds, IReadOnlyList<Guid> planLibraryIds)
    {
        _operations = operations;
        _nodes = nodes;
        _libraryIds = libraryIds;
        _rootIds = rootIds;
        _planLibraryIds = planLibraryIds;
    }

    /// <summary>
    /// Gets the rows for the items of a plan.
    /// </summary>
    /// <param name="context">The database context.</param>
    /// <param name="operations">The operations that save an item, each item once.</param>
    /// <param name="planLibraryIds">The IDs of the libraries that the plan is about.</param>
    /// <returns>The rows, in the same order.</returns>
    public static IReadOnlyList<ItemRow> GetRows(JellyfinDbContext context, IReadOnlyList<PersistenceOperation> operations, IReadOnlyList<Guid> planLibraryIds)
    {
        var operationsById = operations.ToDictionary(o => o.ItemId);
        var storedIds = operations
            .SelectMany(o => new[] { o.Item!.ParentId, o.Item.OwnerId })
            .Where(id => !id.Equals(Guid.Empty) && !operationsById.ContainsKey(id))
            .Distinct()
            .ToArray();
        var ancestors = context.AncestorIds
            .AsNoTracking()
            .WhereOneOrMany(storedIds, e => e.ItemId)
            .Select(e => new { e.ItemId, e.ParentItemId })
            .ToLookup(e => e.ItemId, e => e.ParentItemId);
        var libraryType = typeof(CollectionFolder).FullName;
        var libraryIds = context.BaseItems.Where(e => e.Type == libraryType).Select(e => e.Id).ToHashSet();

        var idsToRead = storedIds.Concat(ancestors.SelectMany(a => a)).Concat(libraryIds).Distinct().ToArray();
        var stored = context.BaseItems
            .AsNoTracking()
            .WhereOneOrMany(idsToRead, e => e.Id)
            .Select(e => new { e.Id, e.Type, e.TopParentId, e.Tags })
            .ToDictionary(e => e.Id);

        // An item of the plan can also lie around one that is stored. It gets its own row from the plan, not from here, where
        // its ancestors are unknown.
        var nodes = stored.Values.Where(e => !operationsById.ContainsKey(e.Id)).ToDictionary(
            e => e.Id,
            e => new Node(
                ancestors[e.Id].ToList(),
                e.TopParentId,
                SplitTags(e.Tags).Concat(ancestors[e.Id].Where(stored.ContainsKey).SelectMany(a => SplitTags(stored[a].Tags))).ToList()));

        var rootType = typeof(AggregateFolder).FullName;
        var rootIds = stored.Values.Where(e => e.Type == rootType).Select(e => e.Id)
            .Concat(operations.Where(o => o.Item is AggregateFolder).Select(o => o.ItemId))
            .ToHashSet();

        var ancestry = new PlanAncestry(operationsById, nodes, libraryIds, rootIds, planLibraryIds);
        return operations.Select(ancestry.CreateRow).ToList();
    }

    private static string[] SplitTags(string? tags) => tags?.Split('|', StringSplitOptions.RemoveEmptyEntries) ?? [];

    private ItemRow CreateRow(PersistenceOperation operation)
    {
        var item = operation.Item!;
        var node = GetNode(item.Id)!;
        return new ItemRow(
            item,
            item.SupportsAncestors ? node.AncestorIds : null,
            node.TopParentId,
            node.Tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private Node? GetNode(Guid id)
    {
        if (_nodes.TryGetValue(id, out var node))
        {
            return node;
        }

        if (!_operations.TryGetValue(id, out var operation))
        {
            return null;
        }

        // Guards against items that are in themselves.
        var item = operation.Item!;
        _nodes[id] = new Node([], null, item.Tags);

        node = CreateNode(item);
        _nodes[id] = node;
        return node;
    }

    private Node CreateNode(BaseItem item)
    {
        if (!item.ParentId.Equals(Guid.Empty))
        {
            // The folder of the library can have been stored before the library was, so it does not always know that.
            var parent = GetNode(item.ParentId);
            var parentIds = parent?.AncestorIds ?? [];
            var missingIds = _planLibraryIds.Where(l => !parentIds.Contains(l) && !l.Equals(item.ParentId)).ToList();

            // Without a season folder, the season of an episode is not its parent.
            Guid[] seasonIds = item is Episode episode && !episode.SeasonId.Equals(Guid.Empty) && !episode.SeasonId.Equals(item.ParentId) && !parentIds.Contains(episode.SeasonId)
                ? [episode.SeasonId]
                : [];
            return new Node(
                [item.ParentId, .. parentIds.Where(a => !a.Equals(item.ParentId)), .. missingIds, .. seasonIds],
                IsTopParent(item) ? item.Id : parent?.TopParentId,
                [.. item.Tags, .. parent?.Tags ?? [], .. missingIds.SelectMany(l => GetNode(l)?.Tags ?? [])]);
        }

        // An extra is not in a folder, but belongs to the same libraries as its owner.
        var ownerAncestors = item.OwnerId.Equals(Guid.Empty) ? [] : GetNode(item.OwnerId)?.AncestorIds ?? [];
        var libraries = ownerAncestors.Where(_libraryIds.Contains).ToList();
        return new Node(libraries, IsTopParent(item) ? item.Id : null, [.. item.Tags, .. libraries.SelectMany(l => GetNode(l)?.Tags ?? [])]);
    }

    // The same as BaseItem.IsTopParent, but without loading the parent.
    private bool IsTopParent(BaseItem item)
        => item is BasePluginFolder or Channel or IHasCollectionType { CollectionType: CollectionType.livetv } || _rootIds.Contains(item.ParentId);

    /// <summary>
    /// What an item passes on to the items in it.
    /// </summary>
    /// <param name="AncestorIds">The IDs of everything it lies in.</param>
    /// <param name="TopParentId">The ID of the library folder it lies in.</param>
    /// <param name="Tags">Its tags and those of everything it lies in.</param>
    private sealed record Node(IReadOnlyList<Guid> AncestorIds, Guid? TopParentId, IReadOnlyList<string> Tags);
}
