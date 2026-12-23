using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Scanner.Identity;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Finds out which new containers are stored already under another path.
/// </summary>
/// <remarks>
/// Stage 2.5 already found those it could recognise by the path and the metadata files. This adds what the online providers
/// said about the container and what happened to the files in it.
/// </remarks>
internal sealed class ContainerMatcher
{
    private readonly ILibraryManager _libraryManager;
    private readonly StoredItems _storedItems;
    private readonly MovedItemUpdater _updater;
    private readonly IFileSystem _fileSystem;
    private readonly IItemIdentityService _identities;
    private readonly IFileComparer _files;

    /// <summary>
    /// Initializes a new instance of the <see cref="ContainerMatcher"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="storedItems">The stored items.</param>
    /// <param name="updater">Combines a new item with the stored one.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="identities">Tells which items are the same.</param>
    /// <param name="files">Tells which folders are gone.</param>
    public ContainerMatcher(
        ILibraryManager libraryManager,
        StoredItems storedItems,
        MovedItemUpdater updater,
        IFileSystem fileSystem,
        IItemIdentityService identities,
        IFileComparer files)
    {
        _libraryManager = libraryManager;
        _storedItems = storedItems;
        _updater = updater;
        _fileSystem = fileSystem;
        _identities = identities;
        _files = files;
    }

    /// <summary>
    /// Matches new containers with stored ones, and with each other.
    /// </summary>
    /// <param name="state">The state of the plan. Moved files have to be matched already.</param>
    public void Match(PlanState state)
    {
        var containers = state.Items.Where(i => i.Container is not null).ToList();
        if (!containers.Exists(i => i.IsNew))
        {
            return;
        }

        MatchByProviderIds(state, containers);
        MatchByMovedChildren(state, containers);
        MatchByParent(state, containers);
    }

    private static bool IsBefore(BaseItem a, BaseItem b) => IdentityKey.FromOptionalPath(a.Path) < IdentityKey.FromOptionalPath(b.Path);

    private static void Merge(PlanItem item, PlanItem target)
    {
        item.MergedInto = target;
        if (item.Item is Folder { DateLastMediaAdded: { } date } && target.Item is Folder folder && (folder.DateLastMediaAdded is null || folder.DateLastMediaAdded < date))
        {
            target.Set(folder.DateLastMediaAdded, date, v => folder.DateLastMediaAdded = v);
        }
    }

    private void MatchByProviderIds(PlanState state, IReadOnlyList<PlanItem> containers)
    {
        foreach (var group in containers.Where(i => i.IsNew && ItemIdentity.FromItem(i.Item).ProviderIds.Count > 0).GroupBy(i => i.Item.GetType()))
        {
            var providerIds = group
                .SelectMany(i => ItemIdentity.FromItem(i.Item).ProviderIds)
                .GroupBy(id => id.Key, id => id.Value, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Distinct().ToArray(), StringComparer.OrdinalIgnoreCase);
            var candidates = _identities.CreateIndex(_storedItems.GetByProviderIds(state.Input.LibraryId, group.Key, providerIds), ItemIdentity.FromItem);

            // If two new ones are the same, the first by path stays.
            foreach (var item in group)
            {
                var matches = candidates.Find(ItemIdentity.FromItem(item.Item)).Select(m => m.Item).ToList();
                if (matches.Find(c => state.FindStored(c.Id) is null && IsFolderGone(c, state)) is { } moved)
                {
                    Move(state, item, moved);
                }
                else if (containers.FirstOrDefault(i => i != item && i.IsWritten && (!i.IsNew || IsBefore(i.Item, item.Item)) && CanMerge(item.Item, i.Item)) is { } other)
                {
                    Merge(item, other);
                }
                else if (matches.Find(c => CanMerge(item.Item, state.FindStored(c.Id)?.Item ?? c)) is { } stored)
                {
                    Merge(item, state.GetOrAdd(stored).Target);
                }
            }
        }
    }

    // Without provider IDs, a container goes where its files went. Starts with the innermost, whose containers then follow.
    private void MatchByMovedChildren(PlanState state, IReadOnlyList<PlanItem> containers)
    {
        var movedFrom = state.Items
            .Where(i => i.Stored is not null && !i.StoredParentId.Equals(Guid.Empty))
            .ToLookup(i => i.Item.ParentId, i => i.StoredParentId);
        if (movedFrom.Count == 0)
        {
            return;
        }

        // An outer container can follow an inner one, so the parents are needed as well.
        var candidates = _storedItems.GetWithParents(movedFrom.SelectMany(g => g));
        var followed = new Dictionary<Guid, Guid>();
        foreach (var item in containers.Reverse().Where(i => i.IsNew))
        {
            var oldParentIds = movedFrom[item.OriginalId]
                .Concat(containers.Where(c => c.Item.ParentId.Equals(item.OriginalId) && followed.ContainsKey(c.OriginalId)).Select(c => followed[c.OriginalId]))
                .Where(id => state.FindStored(id) is null)
                .GroupBy(id => id)
                .OrderByDescending(g => g.Count())
                .Select(g => g.Key)
                .ToList();
            var match = oldParentIds
                .Where(candidates.ContainsKey)
                .Select(id => candidates[id])
                .FirstOrDefault(c => c.GetType() == item.Item.GetType() && IsFolderGone(c, state) && (c.Path is null || item.Item.Path is not null));
            if (match is not null)
            {
                followed[item.OriginalId] = match.ParentId;
                Move(state, item, match);
            }
        }
    }

    // What is in a container that turned out to be a stored one is stored as well, for example its seasons.
    private void MatchByParent(PlanState state, IReadOnlyList<PlanItem> containers)
    {
        var children = _storedItems
            .GetChildren(containers.Where(i => i.IsNew).Select(GetStoredParent).Select(p => p?.Stored).OfType<BaseItem>())
            .ToDictionary(g => g.Key, g => g.ToList());
        foreach (var item in containers.Where(i => i.IsNew))
        {
            var parent = GetStoredParent(item);
            if (parent is null)
            {
                continue;
            }

            var sibling = containers
                .FirstOrDefault(i => i != item && i.IsWritten && IsSameChild(i.Item, item.Item) && GetParentId(i).Equals(parent.Id));
            if (sibling is not null)
            {
                Merge(item, sibling);
                continue;
            }

            if (parent.Stored is null)
            {
                continue;
            }

            // It can have been matched just now.
            if (!children.TryGetValue(parent.Stored.Id, out var stored))
            {
                stored = _storedItems.GetChildren([parent.Stored])[parent.Stored.Id].ToList();
                children[parent.Stored.Id] = stored;
            }

            if (stored.FirstOrDefault(c => IsSameChild(c, item.Item)) is not { } match)
            {
                continue;
            }

            if (state.FindStored(match.Id) is { } planned)
            {
                Merge(item, planned.Target);
            }
            else if (IsFolderGone(match, state))
            {
                Move(state, item, match);
            }
            else
            {
                Merge(item, state.GetOrAdd(match));
            }
        }

        PlanItem? GetStoredParent(PlanItem item) => containers.FirstOrDefault(i => i.OriginalId.Equals(item.Item.ParentId) && !i.Id.Equals(i.OriginalId))?.Target;

        Guid GetParentId(PlanItem item) => containers.FirstOrDefault(i => i.OriginalId.Equals(item.Item.ParentId))?.Id ?? item.Item.ParentId;
    }

    private void Move(PlanState state, PlanItem item, BaseItem stored)
    {
        state.SetStored(item, stored);
        _updater.Update(item);
    }

    private bool IsSameChild(BaseItem a, BaseItem b) => _identities.IsSameChild(ItemIdentity.FromItem(a), ItemIdentity.FromItem(b));

    // Two folders with the same series are one series, unless the server is told to keep them apart. The key says so: it
    // contains the ID of the item if it stands for nothing but itself.
    private bool CanMerge(BaseItem item, BaseItem other)
        => item is Series
            && !string.IsNullOrEmpty(item.PresentationUniqueKey)
            && !item.PresentationUniqueKey.Contains(item.Id.ToString("N", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            && string.Equals(item.PresentationUniqueKey, other.PresentationUniqueKey, StringComparison.Ordinal)
            && _identities.IsSame(ItemIdentity.FromItem(item), ItemIdentity.FromItem(other));

    private bool IsFolderGone(BaseItem item, PlanState state)
    {
        if (string.IsNullOrEmpty(item.Path))
        {
            return true;
        }

        var locations = (_libraryManager.GetItemById(state.Input.LibraryId) as ICollectionFolder)?.PhysicalLocations ?? [];
        return state.Input.IsLibraryRootReachable && _files.IsFolderGone(item.Path, locations, new DirectoryService(_fileSystem));
    }
}
