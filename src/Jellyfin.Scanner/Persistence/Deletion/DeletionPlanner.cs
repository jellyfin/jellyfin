using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Persistence.Deletion;

/// <summary>
/// Decides what is deleted: items whose files are gone, what belongs to them, and containers that have nothing left in them.
/// </summary>
internal sealed class DeletionPlanner
{
    private readonly StoredItems _storedItems;
    private readonly IFileSystem _fileSystem;

    /// <summary>
    /// Initializes a new instance of the <see cref="DeletionPlanner"/> class.
    /// </summary>
    /// <param name="storedItems">The stored items.</param>
    /// <param name="fileSystem">The file system.</param>
    public DeletionPlanner(StoredItems storedItems, IFileSystem fileSystem)
    {
        _storedItems = storedItems;
        _fileSystem = fileSystem;
    }

    /// <summary>
    /// Adds the deletions to the plan.
    /// </summary>
    /// <param name="state">The state of the plan, with everything else decided.</param>
    public void Plan(PlanState state)
    {
        if (!state.Input.IsLibraryRootReachable)
        {
            return;
        }

        foreach (var item in state.Removed.Values.ToList())
        {
            state.Delete(item);
        }

        DeleteOwned(state);
        DeleteEmptyContainers(state);
    }

    /// <summary>
    /// Plans the deletion of containers that have no items, and of those around them that become empty.
    /// </summary>
    /// <param name="libraryId">The ID of the library.</param>
    /// <param name="containers">The containers without items.</param>
    /// <returns>The state of a plan that only deletes.</returns>
    public PlanState PlanAbandoned(Guid libraryId, IEnumerable<BaseItem> containers)
    {
        var state = new PlanState(new PersistenceInput { LibraryId = libraryId });
        var candidates = containers.Where(c => !IsLibraryFolder(c)).ToList();
        var abandonedIds = GetAbandonedIds(candidates);
        var abandoned = candidates.Where(c => abandonedIds.Contains(c.Id)).ToList();
        var children = GetOtherChildren(state, abandoned);
        foreach (var container in abandoned)
        {
            DeleteContainer(state, container, children);
        }

        DeleteEmptyContainers(state);
        return state;
    }

    // The folders of the library itself always stay.
    private static bool IsLibraryFolder(BaseItem item) => item is not Folder || item is ICollectionFolder or AggregateFolder or UserRootFolder || item.IsTopParent;

    // What is still in an empty container are items without a file, such as missing episodes.
    private static void DeleteContainer(PlanState state, BaseItem container, ILookup<Guid, BaseItem> children)
    {
        foreach (var child in children[container.Id].Where(c => state.FindStored(c.Id) is null))
        {
            state.Delete(child);
        }

        state.Delete(container);
    }

    // A container without items whose folder still has something in it stays, because the user put that there. A box set does not need
    // anything in its folder: what it lists can be anywhere.
    private HashSet<Guid> GetAbandonedIds(IEnumerable<BaseItem> containers)
    {
        var contents = containers.Where(c => c is not BoxSet || string.IsNullOrEmpty(c.Path) || !_fileSystem.DirectoryExists(c.Path)).DistinctBy(c => c.Id).ToDictionary(
            c => c.Id,
            c => string.IsNullOrEmpty(c.Path) || !_fileSystem.DirectoryExists(c.Path) ? [] : _fileSystem.GetFileSystemEntryPaths(c.Path).ToList());
        var stored = _storedItems.GetByPaths(contents.Values.SelectMany(p => p));

        // Unless it is an item that is stored somewhere else, such as an audiobook of which only one file is left.
        return contents
            .Where(c => c.Value.Count == 0 || c.Value.SelectMany(p => stored[p]).Any(i => i.OwnerId.Equals(Guid.Empty) && !PlanItem.GetContainerIds(i).Contains(c.Key)))
            .Select(c => c.Key)
            .ToHashSet();
    }

    private ILookup<Guid, BaseItem> GetOtherChildren(PlanState state, IReadOnlyCollection<BaseItem> containers)
        => GetOtherChildren(state, _storedItems.GetKnownChildren(containers));

    // What the plan knows already does not have to be loaded.
    private ILookup<Guid, BaseItem> GetOtherChildren(PlanState state, IEnumerable<IGrouping<Guid, KnownItem>> children)
    {
        var others = children.SelectMany(g => g.Where(c => !state.IsGone(c.ItemId) && state.FindStored(c.ItemId) is null).Select(c => (ContainerId: g.Key, c.ItemId))).ToList();
        var items = _storedItems.GetByIds(others.Select(c => c.ItemId));
        return others.Where(c => items.ContainsKey(c.ItemId)).ToLookup(c => c.ContainerId, c => items[c.ItemId]);
    }

    // What was given to another item is part of the plan.
    private void DeleteOwned(PlanState state)
    {
        foreach (var item in state.Items.Where(i => i.IsWritten && i.Stored is not null && state.IsGone(i.Item.OwnerId)).ToList())
        {
            item.IsDropped = true;
            state.Delete(item.Stored!);
        }

        foreach (var item in _storedItems.GetOwned(state.Deleted.Select(i => i.Id)).Where(i => state.FindStored(i.Id) is null))
        {
            state.Delete(item);
        }
    }

    private void DeleteEmptyContainers(PlanState state)
    {
        var parents = state.Items.Where(i => i.IsWritten).SelectMany(i => PlanItem.GetContainerIds(i.Item)).ToHashSet();
        var paths = state.Items.Where(i => i.IsWritten && !string.IsNullOrEmpty(i.Item.Path)).Select(i => i.Item.Path).ToHashSet(IdentityKey.PathComparer);
        var checkedIds = new HashSet<Guid> { Guid.Empty };
        var ids = state.Deleted.SelectMany(PlanItem.GetContainerIds)
            .Concat(state.Items.Where(i => i.Stored is not null).SelectMany(i => i.StoredContainerIds.Except(PlanItem.GetContainerIds(i.Item))))
            .ToList();

        while (ids.Count > 0)
        {
            var containers = _storedItems.GetByIds(ids.Where(id => !parents.Contains(id) && checkedIds.Add(id)));
            var children = _storedItems.GetKnownChildren(containers.Values);

            // One that only has others of them in it can be empty by the time it is its turn.
            var candidates = containers.Values
                .Where(c => !IsLibraryFolder(c) && !children[c.Id].Any(i => !i.IsVirtualItem && !containers.ContainsKey(i.ItemId) && IsLeft(i.ItemId, c.Id)))
                .ToList();
            var candidateIds = candidates.Select(c => c.Id).ToHashSet();

            // A folder can also have become something else, such as a series, which has the same path.
            var abandonedIds = GetAbandonedIds(candidates.Where(c => !paths.Contains(c.Path)));
            var otherChildren = GetOtherChildren(state, children.Where(g => candidateIds.Contains(g.Key)));
            ids = [];
            foreach (var container in candidates.Where(c => !state.IsGone(c.Id) && state.FindStored(c.Id)?.Source is null))
            {
                if ((paths.Contains(container.Path) || abandonedIds.Contains(container.Id))
                    && !children[container.Id].Any(i => !i.IsVirtualItem && IsLeft(i.ItemId, container.Id)))
                {
                    DeleteContainer(state, container, otherChildren);
                    ids.Add(container.ParentId);
                }
            }
        }

        bool IsLeft(Guid id, Guid containerId) => !state.IsGone(id) && (state.FindStored(id) is not { } item || PlanItem.GetContainerIds(item.Item).Contains(containerId));
    }
}
