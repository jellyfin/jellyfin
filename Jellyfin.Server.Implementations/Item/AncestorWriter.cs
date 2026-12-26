#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Server.Implementations.Item;

/// <summary>
/// Writes the links of items to everything they lie in. Whatever is linked to an item is deleted together with it.
/// </summary>
internal static class AncestorWriter
{
    /// <summary>
    /// Replaces the links of items. The caller saves the changes.
    /// </summary>
    /// <param name="context">The database context.</param>
    /// <param name="ancestorIds">The IDs of everything that each item lies in, by the ID of the item.</param>
    public static void Replace(JellyfinDbContext context, IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> ancestorIds)
    {
        var stored = context.AncestorIds.WhereOneOrMany(ancestorIds.Keys.ToList(), e => e.ItemId).ToDictionary(e => (e.ItemId, e.ParentItemId));
        foreach (var (itemId, parentIds) in ancestorIds)
        {
            foreach (var parentId in parentIds)
            {
                if (!stored.Remove((itemId, parentId)))
                {
                    context.AncestorIds.Add(new AncestorId
                    {
                        ParentItemId = parentId,
                        ItemId = itemId,
                        Item = null!,
                        ParentItem = null!
                    });
                }
            }
        }

        context.AncestorIds.RemoveRange(stored.Values);
    }

    /// <summary>
    /// Lets everything in some folders follow after the folders themselves were stored in another place. Otherwise it would be deleted together
    /// with what the folders were in before.
    /// </summary>
    /// <remarks>
    /// The number of queries depends on how deep the folders are, but not on the number of folders or items.
    /// </remarks>
    /// <param name="context">The database context. The caller owns the transaction.</param>
    /// <param name="folderIds">The IDs of the folders. One of them can be in another one.</param>
    public static void UpdateContents(JellyfinDbContext context, IReadOnlyCollection<Guid> folderIds)
    {
        var contents = GetContents(context, folderIds);
        if (contents.Count == 0)
        {
            return;
        }

        var libraryType = typeof(CollectionFolder).FullName;
        var libraryIds = context.BaseItems.Where(e => e.Type == libraryType).Select(e => e.Id).ToHashSet();
        var stored = context.AncestorIds
            .AsNoTracking()
            .WhereOneOrMany(folderIds.Union(contents.Keys).ToList(), e => e.ItemId)
            .Select(e => new { e.ItemId, e.ParentItemId })
            .ToLookup(e => e.ItemId, e => e.ParentItemId);
        var ancestorIds = new Dictionary<Guid, IReadOnlySet<Guid>>();
        Replace(context, contents.Keys.ToDictionary(id => id, GetAncestors));
        context.SaveChanges();
        context.ChangeTracker.Clear();

        IReadOnlySet<Guid> GetAncestors(Guid id)
        {
            if (ancestorIds.TryGetValue(id, out var known))
            {
                return known;
            }

            // Also guards against items that are in themselves.
            ancestorIds[id] = stored[id].ToHashSet();
            if (contents.TryGetValue(id, out var item))
            {
                // An item can be in more libraries than its folder, and an episode in a season that is somewhere else. That stays the same.
                ancestorIds[id] = GetAncestors(item.FolderId)
                    .Where(a => !libraryIds.Contains(a))
                    .Append(item.FolderId)
                    .Concat(stored[id].Where(a => libraryIds.Contains(a) || a.Equals(item.SeasonId)))
                    .ToHashSet();
            }

            return ancestorIds[id];
        }
    }

    // Extras are not in a folder, and only linked to their libraries.
    private static Dictionary<Guid, (Guid FolderId, Guid SeasonId)> GetContents(JellyfinDbContext context, IReadOnlyCollection<Guid> folderIds)
    {
        var contents = new Dictionary<Guid, (Guid FolderId, Guid SeasonId)>();
        var folders = folderIds.ToList();
        while (folders.Count > 0)
        {
            // Nothing twice, or items that are in themselves would go on forever.
            folders = context.BaseItems
                .AsNoTracking()
                .WhereOneOrMany(folders, e => e.ParentId!.Value)
                .Select(e => new { e.Id, FolderId = e.ParentId!.Value, e.SeasonId })
                .AsEnumerable()
                .Where(e => contents.TryAdd(e.Id, (e.FolderId, e.SeasonId ?? Guid.Empty)))
                .Select(e => e.Id)
                .ToList();
        }

        return contents;
    }
}
