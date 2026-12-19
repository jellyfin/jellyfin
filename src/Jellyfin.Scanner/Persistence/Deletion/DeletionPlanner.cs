using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Entities;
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
        foreach (var container in containers.Where(c => !IsLibraryFolder(c) && IsAbandoned(c)))
        {
            DeleteContainer(state, container);
        }

        DeleteEmptyContainers(state);
        return state;
    }

    // The folders of the library itself always stay.
    private static bool IsLibraryFolder(BaseItem item) => item is not Folder || item is ICollectionFolder or AggregateFolder or UserRootFolder || item.IsTopParent;

    // A container without items whose folder still has something in it stays, because the user put that there.
    private bool IsAbandoned(BaseItem container)
        => string.IsNullOrEmpty(container.Path)
            || !_fileSystem.DirectoryExists(container.Path)
            || !_fileSystem.GetFileSystemEntryPaths(container.Path).Any();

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

    // What is still in it are items without a file, such as missing episodes.
    private void DeleteContainer(PlanState state, BaseItem container)
    {
        foreach (var child in _storedItems.GetChildren(container).Where(c => state.FindStored(c.Id) is null))
        {
            state.Delete(child);
        }

        state.Delete(container);
    }

    private void DeleteEmptyContainers(PlanState state)
    {
        var parents = state.Items.Where(i => i.IsWritten).SelectMany(i => PlanItem.GetContainerIds(i.Item)).ToHashSet();
        var paths = state.Items.Where(i => i.IsWritten && !string.IsNullOrEmpty(i.Item.Path)).Select(i => i.Item.Path).ToHashSet(StringComparer.Ordinal);
        var checkedIds = new HashSet<Guid> { Guid.Empty };
        var ids = state.Deleted.SelectMany(PlanItem.GetContainerIds)
            .Concat(state.Items.Where(i => i.Stored is not null).SelectMany(i => i.StoredContainerIds.Except(PlanItem.GetContainerIds(i.Item))))
            .ToList();

        while (ids.Count > 0)
        {
            var containers = _storedItems.GetByIds(ids.Where(id => !parents.Contains(id) && checkedIds.Add(id)));
            ids = [];
            foreach (var container in containers.Values.Where(c => !IsLibraryFolder(c) && !state.IsGone(c.Id) && state.FindStored(c.Id)?.Source is null))
            {
                // A folder can also have become something else, such as a series, which has the same path.
                if ((paths.Contains(container.Path) || IsAbandoned(container)) && !_storedItems.GetChildIds(container).Any(id => IsLeft(id, container.Id)))
                {
                    DeleteContainer(state, container);
                    ids.Add(container.ParentId);
                }
            }
        }

        bool IsLeft(Guid id, Guid containerId) => !state.IsGone(id) && (state.FindStored(id) is not { } item || PlanItem.GetContainerIds(item.Item).Contains(containerId));
    }
}
