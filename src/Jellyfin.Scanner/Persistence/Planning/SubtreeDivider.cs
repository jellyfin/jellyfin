using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Divides the items of a library into transactions. Stage 3 goes through them in the same order, so it is known before it starts.
/// </summary>
internal static class SubtreeDivider
{
    // Small parts are combined up to this many items. Each commit writes every database page it touched, and items of one
    // library share many index pages, so a few larger transactions write far less than many small ones. A transaction is
    // still bounded: at most this many items plus one part that cannot be divided, such as a series.
    private const int MinimumSize = 100;

    /// <summary>
    /// Divides items.
    /// </summary>
    /// <typeparam name="T">The type of the items.</typeparam>
    /// <param name="containers">The containers.</param>
    /// <param name="items">The other items.</param>
    /// <param name="getSource">Gets what an item is.</param>
    /// <param name="removedFiles">The files of the library that are gone.</param>
    /// <returns>The transactions, in the order of their paths. Each has one or more parts that do not depend on each other.</returns>
    public static IEnumerable<IReadOnlyList<SubtreePart<T>>> Divide<T>(
        IReadOnlyCollection<T> containers,
        IReadOnlyCollection<T> items,
        Func<T, IdentifiedItem> getSource,
        IReadOnlyList<ScannedFile> removedFiles)
    {
        var detached = GetDetachedFolders(containers.Select(getSource).ToList(), items.Select(getSource), removedFiles);
        var groups = new Groups();
        foreach (var item in containers.Concat(items).Select(getSource))
        {
            // An item is stored with the outermost container it lies in that is not stored on its own, such as a series, an
            // artist or a box set, and with that come all containers in between. The containers are listed outermost first,
            // and the detached folders come before all others.
            if (item.Containers.FirstOrDefault(c => !detached.Contains(c.Item.Id)) is { } outermost)
            {
                groups.Join(item.Item.Id, outermost.Item.Id);
            }

            // An extra is stored with its owner. If that one is not part of the scan, the extra is on its own.
            if (!item.Item.OwnerId.Equals(Guid.Empty))
            {
                groups.Join(item.Item.Id, item.Item.OwnerId);
            }
        }

        var containersByGroup = containers.ToLookup(c => groups.Find(getSource(c).Item.Id));
        var itemsByGroup = items.ToLookup(i => groups.Find(getSource(i).Item.Id));

        // A detached folder is stored before anything that lies in it, the outer ones first.
        var ids = containersByGroup.Select(g => g.Key)
            .Union(itemsByGroup.Select(g => g.Key))
            .OrderBy(id => !detached.Contains(id))
            .ThenBy(id => containersByGroup[id].Concat(itemsByGroup[id]).Select(GetPath).Where(p => p.Length > 0).Min(IdentityKey.PathComparer), IdentityKey.PathComparer);

        var parts = new List<SubtreePart<T>>();
        var count = 0;
        foreach (var id in ids)
        {
            var part = new SubtreePart<T>(
                containersByGroup[id].OrderBy(c => getSource(c).Containers.Count).ThenBy(GetPath, IdentityKey.PathComparer).ToList(),
                itemsByGroup[id].OrderBy(GetPath, IdentityKey.PathComparer).ToList());
            parts.Add(part);
            count += part.Containers.Count + part.Items.Count;
            if (count >= MinimumSize)
            {
                yield return parts;
                parts = [];
                count = 0;
            }
        }

        if (parts.Count > 0)
        {
            yield return parts;
        }

        string GetPath(T item) => getSource(item).Item.Path ?? string.Empty;
    }

    // A plain folder that lies directly in the library, or only in other plain folders, holds nothing but files that do not
    // depend on each other. Joined with them, a library that has everything in one folder would be one transaction, which
    // holds the database writer for the whole of it. Such a folder is stored on its own instead, and what is in it by type:
    // a movie alone, a series with its seasons, an artist with the albums.
    // A new folder stays with its files if one of them may have been moved: it can then be matched to the stored folder they
    // came from, which needs them in the same plan. Only the folders such a file lies in are kept, not every new one.
    private static HashSet<Guid> GetDetachedFolders(IReadOnlyList<IdentifiedItem> containers, IEnumerable<IdentifiedItem> items, IReadOnlyList<ScannedFile> removedFiles)
    {
        var foldersOfMovedFiles = GetFoldersOfMovedFiles(items, removedFiles);
        return containers
            .Where(c => c.Container is { } container
                && IsDetachable(container)
                && c.Containers.All(IsDetachable))
            .Select(c => c.Item.Id)
            .ToHashSet();

        bool IsDetachable(ContainerInfo container)
            => container.Key.Kind == ContainerKind.Folder && (!container.IsNew || !foldersOfMovedFiles.Contains(container.Item.Id));
    }

    // A moved file is only found by its size, so a new file can only be one if a removed file has the same size. A file whose
    // size is not known yet, such as a disc folder, can be one in any case.
    private static HashSet<Guid> GetFoldersOfMovedFiles(IEnumerable<IdentifiedItem> items, IReadOnlyList<ScannedFile> removedFiles)
    {
        var removedSizes = removedFiles.Select(f => f.Size).Where(s => s > 0).ToHashSet();
        if (removedSizes.Count == 0)
        {
            return [];
        }

        return items
            .Where(i => i.ExistingItemId is null && (i.Item.Size is not > 0 || removedSizes.Contains(i.Item.Size.Value)))
            .SelectMany(i => i.Containers)
            .Where(c => c.Key.Kind == ContainerKind.Folder && c.IsNew)
            .Select(c => c.Item.Id)
            .ToHashSet();
    }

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
