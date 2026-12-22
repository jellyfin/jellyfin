using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Divides the items of a library into parts that do not depend on each other.
/// </summary>
internal static class SubtreeBuilder
{
    // Small parts are combined up to this many items. Each commit writes every database page it touched, and items of one
    // library share many index pages, so a few larger transactions write far less than many small ones. A transaction is
    // still bounded: at most this many items plus one part that cannot be divided, such as a series.
    private const int MinimumSize = 100;

    /// <summary>
    /// Creates the subtrees.
    /// </summary>
    /// <param name="libraryId">The ID of the library.</param>
    /// <param name="containers">The containers.</param>
    /// <param name="items">The other items.</param>
    /// <param name="removedFiles">The files of the library that are gone.</param>
    /// <returns>The subtrees, in the order of their paths.</returns>
    public static IEnumerable<Subtree> Create(Guid libraryId, IReadOnlyCollection<ScanItem> containers, IReadOnlyCollection<ScanItem> items, RemovedFiles removedFiles)
    {
        var detached = GetDetachedFolders(containers, items, removedFiles);
        var groups = new Groups();
        foreach (var item in containers.Concat(items))
        {
            // An item is stored with the outermost container it lies in that is not stored on its own, such as a series, an
            // artist or a box set, and with that come all containers in between. The containers are listed outermost first,
            // and the detached folders come before all others.
            if (item.Source.Containers.FirstOrDefault(c => !detached.Contains(c.Item.Id)) is { } outermost)
            {
                groups.Join(GetId(item), outermost.Item.Id);
            }

            // An extra is stored with its owner. If that one is not part of the scan, the extra is on its own.
            if (!item.Source.Item.OwnerId.Equals(Guid.Empty))
            {
                groups.Join(GetId(item), item.Source.Item.OwnerId);
            }
        }

        var containersByGroup = containers.ToLookup(c => groups.Find(GetId(c)));
        var itemsByGroup = items.ToLookup(i => groups.Find(GetId(i)));

        // A detached folder is stored before anything that lies in it, the outer ones first.
        var ids = containersByGroup.Select(g => g.Key)
            .Union(itemsByGroup.Select(g => g.Key))
            .OrderBy(id => !detached.Contains(id))
            .ThenBy(id => containersByGroup[id].Concat(itemsByGroup[id]).Select(GetPath).Where(p => p.Length > 0).Min(IdentityKey.PathComparer), IdentityKey.PathComparer);

        var parts = new List<Subtree>();
        foreach (var id in ids)
        {
            parts.Add(new Subtree
            {
                LibraryId = libraryId,
                Containers = containersByGroup[id].OrderBy(c => c.Source.Containers.Count).ThenBy(GetPath, IdentityKey.PathComparer).ToList(),
                Items = itemsByGroup[id].OrderBy(GetPath, IdentityKey.PathComparer).ToList(),
                RemovedFiles = removedFiles
            });
            if (parts.Sum(p => p.ItemCount) >= MinimumSize)
            {
                yield return Combine(parts);
                parts = [];
            }
        }

        if (parts.Count > 0)
        {
            yield return Combine(parts);
        }
    }

    // A plain folder that lies directly in the library, or only in other plain folders, holds nothing but files that do not
    // depend on each other. Joined with them, a library that has everything in one folder would be one transaction, which
    // holds the database writer for the whole of it. Such a folder is stored on its own instead, and what is in it by type:
    // a movie alone, a series with its seasons, an artist with the albums.
    // A new folder stays with its files if one of them may have been moved: it can then be matched to the stored folder they
    // came from, which needs them in the same plan. Only the folders such a file lies in are kept, not every new one.
    private static HashSet<Guid> GetDetachedFolders(IReadOnlyCollection<ScanItem> containers, IReadOnlyCollection<ScanItem> items, RemovedFiles removedFiles)
    {
        var foldersOfMovedFiles = GetFoldersOfMovedFiles(items, removedFiles);
        return containers
            .Where(c => c.Source.Container is { } container
                && IsDetachable(container)
                && c.Source.Containers.All(IsDetachable))
            .Select(GetId)
            .ToHashSet();

        bool IsDetachable(ContainerInfo container)
            => container.Key.Kind == ContainerKind.Folder && (!container.IsNew || !foldersOfMovedFiles.Contains(container.Item.Id));
    }

    // A moved file is only found by its size, so a new file can only be one if a removed file has the same size. A file whose
    // size is not known yet, such as a disc folder, can be one in any case.
    private static HashSet<Guid> GetFoldersOfMovedFiles(IReadOnlyCollection<ScanItem> items, RemovedFiles removedFiles)
    {
        var removedSizes = removedFiles.GetAll().Select(f => f.Size).Where(s => s > 0).ToHashSet();
        if (removedSizes.Count == 0)
        {
            return [];
        }

        return items
            .Where(i => i.Source.ExistingItemId is null && (i.Source.Item.Size is not > 0 || removedSizes.Contains(i.Source.Item.Size.Value)))
            .SelectMany(i => i.Source.Containers)
            .Where(c => c.Key.Kind == ContainerKind.Folder && c.IsNew)
            .Select(c => c.Item.Id)
            .ToHashSet();
    }

    private static Subtree Combine(List<Subtree> parts)
        => parts.Count == 1
            ? parts[0]
            : new Subtree
            {
                LibraryId = parts[0].LibraryId,
                Containers = parts.SelectMany(p => p.Containers).ToList(),
                Items = parts.SelectMany(p => p.Items).ToList(),
                Parts = parts,
                RemovedFiles = parts[0].RemovedFiles
            };

    private static Guid GetId(ScanItem item) => item.Source.Item.Id;

    private static string GetPath(ScanItem item) => item.Source.Item.Path ?? string.Empty;

    /// <summary>
    /// Knows which IDs belong together.
    /// </summary>
    private sealed class Groups
    {
        private readonly Dictionary<Guid, Guid> _parents = [];

        public void Join(Guid a, Guid b)
        {
            var (groupA, groupB) = (Find(a), Find(b));
            if (!groupA.Equals(groupB))
            {
                _parents[groupA] = groupB;
            }
        }

        public Guid Find(Guid id)
        {
            var group = id;
            while (_parents.TryGetValue(group, out var parent))
            {
                group = parent;
            }

            // So that the next one gets there at once.
            while (!id.Equals(group))
            {
                (_parents[id], id) = (group, _parents[id]);
            }

            return group;
        }
    }
}
