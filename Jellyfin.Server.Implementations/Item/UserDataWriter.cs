#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Server.Implementations.Item;

/// <summary>
/// Hands the data that users left on deleted items to the items with the same keys.
/// </summary>
/// <remarks>
/// The number of queries does not depend on the number of items.
/// </remarks>
internal static class UserDataWriter
{
    /// <summary>
    /// Copies the data of items to the items that take their place, for users who have none there.
    /// </summary>
    /// <remarks>
    /// This is for items without a key in common. If they have one, <see cref="Save"/> lets the newer data win afterwards.
    /// </remarks>
    /// <param name="context">The database context. The caller owns the transaction.</param>
    /// <param name="replacements">The IDs of the new items, by the IDs of the old ones.</param>
    /// <param name="keys">The keys of the new items by their IDs. Nothing is copied to items that are not listed.</param>
    public static void Copy(JellyfinDbContext context, IReadOnlyDictionary<Guid, Guid> replacements, IReadOnlyDictionary<Guid, IReadOnlyList<string>> keys)
    {
        var existing = context.UserData
            .WhereOneOrMany(replacements.Values.Distinct().ToArray(), e => e.ItemId)
            .Select(e => new { e.ItemId, e.UserId })
            .AsEnumerable()
            .Select(e => (e.ItemId, e.UserId))
            .ToHashSet();
        var rows = context.UserData
            .AsNoTracking()
            .WhereOneOrMany(replacements.Keys.ToArray(), e => e.ItemId)
            .AsEnumerable()
            .Where(e => !existing.Contains((replacements[e.ItemId], e.UserId)))
            .GroupBy(e => (ItemId: replacements[e.ItemId], e.UserId));
        foreach (var group in rows)
        {
            if (keys.TryGetValue(group.Key.ItemId, out var itemKeys))
            {
                var winner = GetNewest(group);
                context.UserData.AddRange(itemKeys.Distinct().Select(key => Copy(winner, group.Key.ItemId, key)));
            }
        }

        context.SaveChanges();
    }

    /// <summary>
    /// Merges left data into that of the items. The newer one wins, and is stored under all keys of the item.
    /// </summary>
    /// <param name="context">The database context. The caller owns the transaction.</param>
    /// <param name="items">The IDs and keys of the items. Left data goes to the first item with its key.</param>
    /// <returns>The data of the items, by the ID of the item.</returns>
    public static ILookup<Guid, UserData> Save(JellyfinDbContext context, IReadOnlyList<(Guid ItemId, IReadOnlyList<string> Keys)> items)
    {
        var keys = items.SelectMany(i => i.Keys).Distinct().ToArray();
        var ids = items.Select(i => i.ItemId).ToArray();
        var detached = context.UserData
            .AsNoTracking()
            .Where(e => e.ItemId == BaseItemRepository.PlaceholderId)
            .WhereOneOrMany(keys, e => e.CustomDataKey)
            .AsEnumerable()
            .GroupBy(e => e.CustomDataKey)
            .ToDictionary(g => g.Key, g => g.ToList());
        var stored = context.UserData.AsNoTracking().WhereOneOrMany(ids, e => e.ItemId).ToLookup(e => e.ItemId);

        var result = new List<UserData>();
        var obsolete = new List<UserData>();
        var changed = new List<UserData>();
        foreach (var (itemId, itemKeys) in items)
        {
            var left = new List<UserData>();
            foreach (var key in itemKeys)
            {
                if (detached.Remove(key, out var rows))
                {
                    left.AddRange(rows);
                }
            }

            if (left.Count == 0)
            {
                result.AddRange(stored[itemId]);
                continue;
            }

            foreach (var rows in left.Concat(stored[itemId]).GroupBy(e => e.UserId).Select(g => g.ToList()))
            {
                var winner = GetNewest(rows);
                obsolete.AddRange(rows);

                // Keys the item no longer reports are carried over: they may only be missing mid-refresh.
                changed.AddRange(itemKeys.Union(rows.Select(r => r.CustomDataKey)).Select(key => Copy(winner, itemId, key)));
            }
        }

        if (changed.Count > 0)
        {
            // The old rows can have the keys of the new ones.
            context.UserData.RemoveRange(obsolete);
            context.SaveChanges();
            context.UserData.AddRange(changed);
            context.SaveChanges();
        }

        return result.Concat(changed).ToLookup(e => e.ItemId);
    }

    private static UserData GetNewest(IEnumerable<UserData> rows)
        => rows
            .OrderByDescending(r => r.LastPlayedDate)
            .ThenByDescending(r => r.PlayCount)
            .ThenByDescending(r => r.PlaybackPositionTicks)
            .First();

    private static UserData Copy(UserData data, Guid itemId, string key)
        => new()
        {
            ItemId = itemId,
            Item = null,
            UserId = data.UserId,
            User = null,
            CustomDataKey = key,
            RetentionDate = null,
            AudioStreamIndex = data.AudioStreamIndex,
            IsFavorite = data.IsFavorite,
            LastPlayedDate = data.LastPlayedDate,
            LastSkippedDate = data.LastSkippedDate,
            Likes = data.Likes,
            PartiallyPlayed = data.PartiallyPlayed,
            PlaybackPositionTicks = data.PlaybackPositionTicks,
            PlayCount = data.PlayCount,
            Played = data.Played,
            Rating = data.Rating,
            SkipCount = data.SkipCount,
            SubtitleStreamIndex = data.SubtitleStreamIndex
        };
}
