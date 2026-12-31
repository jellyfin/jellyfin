using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Everything known about one subtree while its plan is worked out.
/// </summary>
internal sealed class PlanState
{
    private readonly Dictionary<Guid, PlanItem> _byStoredId = [];
    private readonly Dictionary<Guid, PlanItem?> _replacements = [];
    private readonly List<BaseItem> _deleted = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="PlanState"/> class.
    /// </summary>
    /// <param name="input">The subtree.</param>
    public PlanState(PersistenceInput input)
    {
        Input = input;
        Items = input.Containers.Concat(input.Items).Select(i => new PlanItem(i.Item, i)).ToList();
        ByKey = Items.Where(i => i.Container is not null).DistinctBy(i => i.Container!.Key).ToDictionary(i => i.Container!.Key);
    }

    /// <summary>
    /// Gets the subtree.
    /// </summary>
    public PersistenceInput Input { get; }

    /// <summary>
    /// Gets the items: containers first, the outermost of them before those in it.
    /// </summary>
    public List<PlanItem> Items { get; }

    /// <summary>
    /// Gets the containers.
    /// </summary>
    public IReadOnlyDictionary<ContainerKey, PlanItem> ByKey { get; }

    /// <summary>
    /// Gets the stored items whose files are gone and that no new item continues.
    /// </summary>
    public Dictionary<Guid, BaseItem> Removed { get; } = [];

    /// <summary>
    /// Gets the items to delete. What is in an item comes before the item.
    /// </summary>
    public IReadOnlyList<BaseItem> Deleted => _deleted;

    /// <summary>
    /// Makes an item continue a stored one.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="stored">The stored item.</param>
    public void SetStored(PlanItem item, BaseItem stored)
    {
        item.SetStored(stored);
        _byStoredId[stored.Id] = item;
        Removed.Remove(stored.Id);
    }

    /// <summary>
    /// Gets the plan item of a stored item. Adds one if the plan does not have it yet.
    /// </summary>
    /// <param name="stored">The stored item.</param>
    /// <returns>The plan item.</returns>
    public PlanItem GetOrAdd(BaseItem stored)
    {
        if (!_byStoredId.TryGetValue(stored.Id, out var item))
        {
            item = PlanItem.FromStored(stored);
            _byStoredId[stored.Id] = item;
            Items.Add(item);
        }

        return item;
    }

    /// <summary>
    /// Gets the plan item of a stored item.
    /// </summary>
    /// <param name="id">The ID of the stored item.</param>
    /// <returns>The plan item, or <c>null</c> if the plan does not have it.</returns>
    public PlanItem? FindStored(Guid id) => _byStoredId.GetValueOrDefault(id);

    /// <summary>
    /// Deletes a stored item, unless the library is not reachable.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="replacement">The item that takes over its playlist entries and user data, if any.</param>
    public void Delete(BaseItem item, PlanItem? replacement = null)
    {
        if (Input.IsLibraryRootReachable && _replacements.TryAdd(item.Id, replacement))
        {
            _deleted.Add(item);
        }
    }

    /// <summary>
    /// Gets the item that takes over from a deleted one.
    /// </summary>
    /// <param name="id">The ID of the deleted item.</param>
    /// <returns>The item, or <c>null</c> if there is none.</returns>
    public PlanItem? GetReplacement(Guid id) => _replacements.GetValueOrDefault(id);

    /// <summary>
    /// Checks whether a stored item will be gone.
    /// </summary>
    /// <param name="id">The ID.</param>
    /// <returns><c>true</c> if it will.</returns>
    public bool IsGone(Guid id) => Removed.ContainsKey(id) || _replacements.ContainsKey(id);
}
