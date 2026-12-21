using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Finds out which new files are files that are gone from another place. They keep their ID, and with it everything that
/// refers to them.
/// </summary>
internal sealed class MoveMatcher
{
    // The same file is a better match than another one of the same movie.
    private static readonly Func<BaseItem, IEnumerable<object>>[] _rules = [GetFileNameKeys, GetProviderIdKeys, GetTitleKeys, GetDateKeys];

    private readonly MovedItemUpdater _updater;

    /// <summary>
    /// Initializes a new instance of the <see cref="MoveMatcher"/> class.
    /// </summary>
    /// <param name="updater">Combines a new item with the stored one.</param>
    public MoveMatcher(MovedItemUpdater updater)
    {
        _updater = updater;
    }

    /// <summary>
    /// Matches new files with removed ones, the most certain matches first.
    /// </summary>
    /// <param name="state">The state of the plan.</param>
    public void Match(PlanState state)
    {
        foreach (var getKeys in _rules)
        {
            Match(state, getKeys);
        }
    }

    /// <summary>
    /// Checks whether a new item can be found to be a stored one that moved, by any of the rules.
    /// </summary>
    /// <param name="item">The new item.</param>
    /// <param name="stored">The stored item, whose file is gone.</param>
    /// <returns><c>true</c> if a rule can match them.</returns>
    public static bool CouldMatch(BaseItem item, BaseItem stored)
        => _rules.Any(getKeys => getKeys(item).Intersect(getKeys(stored)).Any());

    private static IEnumerable<object> GetProviderIdKeys(BaseItem item)
        => ProviderIdentity.Get(item).Select(id => (object)(item.GetType(), id.Provider.ToUpperInvariant(), id.Id));

    // Without a size only the name is left, and names like "movie.mkv" or "Disc 1" are found in many folders. Such items
    // need their provider IDs to be matched.
    private static IEnumerable<object> GetFileNameKeys(BaseItem item)
        => item.Size > 0
            ? [(item.GetType(), item.ExtraType, item.Size, Path.GetFileName(item.Path))]
            : [];

    private static IEnumerable<object> GetTitleKeys(BaseItem item)
        => item.Size > 0 && !string.IsNullOrEmpty(item.Name)
            ? [(item.GetType(), item.ExtraType, item.Size, item.Name, item.ParentIndexNumber, item.IndexNumber)]
            : [];

    // Renaming a file does not change its date.
    private static IEnumerable<object> GetDateKeys(BaseItem item)
        => item.Size > 0 && item.DateModified > DateTime.MinValue
            ? [(item.GetType(), item.ExtraType, item.Size, item.DateModified.Ticks)]
            : [];

    private void Match(PlanState state, Func<BaseItem, IEnumerable<object>> getKeys)
    {
        if (state.Removed.Count == 0)
        {
            return;
        }

        var removed = state.Removed.Values
            .OrderBy(i => i.Path, StringComparer.Ordinal)
            .SelectMany(i => getKeys(i).Select(key => (Key: key, Item: i)))
            .ToLookup(e => e.Key, e => e.Item);
        foreach (var item in state.Items.Where(i => i.IsNew && i.Container is null && !i.IsPart).ToList())
        {
            // A part is not a movie, and cannot become one without its ID changing.
            var match = getKeys(item.Item).SelectMany(key => removed[key]).FirstOrDefault(i => state.Removed.ContainsKey(i.Id) && !IsPart(i));
            if (match is not null)
            {
                state.SetStored(item, match);
                _updater.Update(item);
            }
        }
    }

    private static bool IsPart(BaseItem item) => item is Video { PrimaryVersionId: null, ExtraType: null } && !item.OwnerId.Equals(Guid.Empty);
}
