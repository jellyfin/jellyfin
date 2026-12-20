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
    // A movie alone is not worth a transaction.
    private const int MinimumSize = 20;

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
        var detached = GetDetachedFolders(containers, removedFiles);
        var groups = new Groups();
        foreach (var item in containers.Concat(items))
        {
            foreach (var container in item.Source.Containers.Where(c => !detached.Contains(c.Item.Id)))
            {
                groups.Join(GetId(item), container.Item.Id);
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
            .ThenBy(id => containersByGroup[id].Concat(itemsByGroup[id]).Select(GetPath).Where(p => p.Length > 0).Min(StringComparer.Ordinal), StringComparer.Ordinal);

        var parts = new List<Subtree>();
        foreach (var id in ids)
        {
            parts.Add(new Subtree
            {
                LibraryId = libraryId,
                Containers = containersByGroup[id].OrderBy(c => c.Source.Containers.Count).ThenBy(GetPath, StringComparer.Ordinal).ToList(),
                Items = itemsByGroup[id].OrderBy(GetPath, StringComparer.Ordinal).ToList(),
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
    // A new folder stays with its files while some of them may have been moved: it can then be matched to the stored folder
    // they came from, which needs them in the same plan.
    private static HashSet<Guid> GetDetachedFolders(IReadOnlyCollection<ScanItem> containers, RemovedFiles removedFiles)
    {
        var mayHaveMoved = removedFiles.GetAll().Count > 0;
        return containers
            .Where(c => c.Source.Container is { } container
                && IsDetachable(container, c.Source.ExistingItemId)
                && c.Source.Containers.All(p => IsDetachable(p, p.ExistingItemId)))
            .Select(GetId)
            .ToHashSet();

        bool IsDetachable(ContainerInfo container, Guid? existingItemId)
            => container.Key.Kind == ContainerKind.Folder && (existingItemId is not null || !mayHaveMoved);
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
