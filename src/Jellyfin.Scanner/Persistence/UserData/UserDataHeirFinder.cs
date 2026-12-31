using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Scanner.Persistence.UserData;

/// <summary>
/// Finds the stored items that get what users did with deleted ones: the video that takes over from another version, what is left in
/// the same folder, and what the scan added anywhere.
/// </summary>
/// <remarks>
/// A new file is stored before the item it takes the place of is deleted, because it could be the old file that was moved. Other
/// copies do not get anything, because the user can have done something else with them.
/// </remarks>
internal sealed class UserDataHeirFinder
{
    // A first scan can add a whole library.
    private const int BatchSize = 1000;

    private readonly StoredItems _storedItems;

    /// <summary>
    /// Initializes a new instance of the <see cref="UserDataHeirFinder"/> class.
    /// </summary>
    /// <param name="storedItems">The stored items.</param>
    public UserDataHeirFinder(StoredItems storedItems)
    {
        _storedItems = storedItems;
    }

    /// <summary>
    /// Finds the items.
    /// </summary>
    /// <param name="state">The state of the plan, with everything else decided.</param>
    /// <returns>The IDs and keys of the items. If several have the same key, the first one gets the data.</returns>
    public IReadOnlyList<(Guid ItemId, IReadOnlyList<string> Keys)> Find(PlanState state)
    {
        var heirs = new List<(Guid, IReadOnlyList<string>)>();
        var deleted = state.Deleted.Where(i => i.UserData is { Count: > 0 }).ToList();
        if (deleted.Count == 0)
        {
            return heirs;
        }

        Add(deleted.Select(i => state.GetReplacement(i.Id)).Where(i => i is { IsNew: false }).Select(i => i!.Item), deleted);

        var folders = _storedItems.GetChildren(_storedItems.GetByIds(deleted.Select(i => i.ParentId)).Values);
        foreach (var folder in deleted.GroupBy(i => i.ParentId))
        {
            Add(folders[folder.Key].OrderBy(i => i.OwnerId.Equals(Guid.Empty) ? 0 : 1), folder);
        }

        foreach (var ids in state.Input.AddedItems.Chunk(BatchSize))
        {
            Add(_storedItems.GetByIds(ids).Values, deleted);
        }

        return heirs;

        void Add(IEnumerable<BaseItem> candidates, IEnumerable<BaseItem> previous)
        {
            var left = previous.SelectMany(i => i.UserData).Select(d => d.CustomDataKey).ToHashSet(StringComparer.Ordinal);
            heirs.AddRange(candidates
                .Where(i => !state.IsGone(i.Id))
                .Select(i => (i.Id, Keys: i.GetUserDataKeys()))
                .Where(i => i.Keys.Exists(left.Contains))
                .Select(i => (i.Id, (IReadOnlyList<string>)i.Keys)));
        }
    }
}
