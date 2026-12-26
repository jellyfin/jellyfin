using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Makes items refer to the IDs that the plan decided on.
/// </summary>
internal sealed class ReferenceUpdater
{
    private readonly StoredItems _storedItems;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReferenceUpdater"/> class.
    /// </summary>
    /// <param name="storedItems">The stored items.</param>
    public ReferenceUpdater(StoredItems storedItems)
    {
        _storedItems = storedItems;
    }

    /// <summary>
    /// Updates all references. The IDs of the items have to be final.
    /// </summary>
    /// <param name="state">The state of the plan.</param>
    public void Update(PlanState state)
    {
        var byOriginalId = state.Items.Where(i => i.Source is not null).DistinctBy(i => i.OriginalId).ToDictionary(i => i.OriginalId);
        foreach (var item in state.Items.Where(i => i.IsWritten))
        {
            item.Item.Id = item.Id;
        }

        foreach (var item in state.Items.Where(i => i.IsWritten && i.Source is not null))
        {
            UpdateReferences(item, id => Find(item, id));
            if (item.Source!.Source is { File: not null } source)
            {
                // It can have been an extra or a version before.
                item.Item.ExtraType = source.Item.ExtraType;
                if (item.Item.ExtraType is null && item.WasOwned)
                {
                    item.Item.OwnerId = Guid.Empty;
                    if (item.Item is Video video)
                    {
                        video.SetPrimaryVersionId(null);
                        video.PresentationUniqueKey = video.CreatePresentationUniqueKey();
                    }
                }
            }
        }

        UpdateOwners(state, byOriginalId);
        UpdateExtrasOfChangedOwners(state);
        UpdateChildrenOfChangedSeries(state);

        // Two containers can have had the same ID, if one of them is stored and was moved from where the other one is now.
        PlanItem? Find(PlanItem item, Guid id)
            => item.Source!.Source.Containers
                .Select(c => state.ByKey.GetValueOrDefault(c.Key))
                .FirstOrDefault(c => c is not null && c.OriginalId.Equals(id))
                ?? byOriginalId.GetValueOrDefault(id);
    }

    private static string? ReplaceId(string? key, Guid oldId, Guid newId)
        => oldId.Equals(newId) ? key : key?.Replace(ToString(oldId), ToString(newId), StringComparison.OrdinalIgnoreCase);

    private static string ToString(Guid id) => id.ToString("N", CultureInfo.InvariantCulture);

    private static string GetSeasonKey(Series series, int number) => series.PresentationUniqueKey + "-" + number.ToString("000", CultureInfo.InvariantCulture);

    private static void UpdateReferences(PlanItem planItem, Func<Guid, PlanItem?> find)
    {
        var item = planItem.Item;
        item.ParentId = find(item.ParentId)?.Id ?? item.ParentId;
        item.PresentationUniqueKey = ReplaceId(item.PresentationUniqueKey, planItem.OriginalId, planItem.Id);

        if (item is not IHasSeries child || find(child.SeriesId) is not { Target.Item: Series series })
        {
            return;
        }

        child.SeriesId = series.Id;
        child.SeriesName = series.Name;
        child.SeriesPresentationUniqueKey = series.PresentationUniqueKey;
        if (item is Season { IndexNumber: { } number })
        {
            item.PresentationUniqueKey = GetSeasonKey(series, number);
        }
        else if (item is Episode episode && find(episode.SeasonId) is { } season)
        {
            episode.SeasonId = season.Id;
            episode.SeasonName = season.Target.Item.Name;
        }
    }

    private void UpdateOwners(PlanState state, Dictionary<Guid, PlanItem> byOriginalId)
    {
        var extras = state.Items.Where(i => i is { IsWritten: true, Source.Source.File: not null, Item.ExtraType: not null }).ToList();
        if (extras.Count == 0)
        {
            return;
        }

        // The owner of a file that did not change is not part of the scan.
        var ownerPaths = extras.ToDictionary(i => i, i => i.Source!.Source.Candidate?.Containers.FirstOrDefault(c => c.Kind == ContainerKind.ExtrasOwner)?.Path);
        var planned = state.Items
            .Where(i => !i.IsDropped && i.Item.ExtraType is null && !string.IsNullOrEmpty(i.Item.Path))
            .ToLookup(i => i.Item.Path, IdentityKey.PathComparer);
        var stored = _storedItems.GetByPaths(ownerPaths.Values.Where(p => p is not null && !planned.Contains(p)));

        foreach (var extra in extras)
        {
            var found = byOriginalId.GetValueOrDefault(extra.Source!.Source.Item.OwnerId)?.Target.Item;
            if (found is null && ownerPaths[extra] is { } path)
            {
                found = planned[path].Select(i => i.Target.Item)
                    .Concat(stored[path].Where(i => i.ExtraType is null && !state.IsGone(i.Id)).OrderBy(i => i.IsFolder))
                    .FirstOrDefault();
            }

            if (found is not null)
            {
                extra.Item.OwnerId = found.Id;
                extra.Item.ParentId = Guid.Empty;
                OwnerMetadata.Copy(extra, found);
            }
            else if (!HasStoredOwner(state, extra))
            {
                // It comes back once there is something that it belongs to. Without an owner it is in no library, and would be taken
                // for a new file in every scan.
                extra.IsDropped = true;
                if (extra.Stored is not null)
                {
                    state.Delete(extra.Stored);
                }
            }
        }
    }

    // Seasons and episodes that did not change are not part of the scan, but have the name and the key of their series, and everything
    // around it as their ancestors. Those with a path are found where the series is now. For the others only the plan knows that they
    // have moved. With the old ancestors, they would be deleted together with a folder that the series is no longer in.
    private void UpdateChildrenOfChangedSeries(PlanState state)
    {
        var changed = state.Items.Where(i => i is { IsWritten: true, Stored: not null, Source: not null } && (IsSeriesChanged(i) || IsSeasonChanged(i))).ToList();
        var stored = _storedItems.GetOfSeries(changed.Select(i => i.Item is Season season ? season.SeriesId : i.Item.Id));
        foreach (var planItem in changed)
        {
            if (planItem.Item is Series series)
            {
                var hasMoved = HasMoved(planItem);
                foreach (var child in stored[series.Id].Where(i => IsUnplanned(i) || (hasMoved && HasNoPath(i))).Select(state.GetOrAdd))
                {
                    child.IsChanged |= hasMoved;
                    var item = (IHasSeries)child.Item;
                    child.Set(item.SeriesName, series.Name, v => item.SeriesName = v);
                    child.Set(item.SeriesPresentationUniqueKey, series.PresentationUniqueKey, v => item.SeriesPresentationUniqueKey = v);
                    if (item is Season { IndexNumber: { } number })
                    {
                        child.Set(child.Item.PresentationUniqueKey, GetSeasonKey(series, number), v => child.Item.PresentationUniqueKey = v);
                    }
                }
            }
            else if (planItem.Item is Season season)
            {
                foreach (var episode in stored[season.SeriesId].OfType<Episode>().Where(e => e.SeasonId.Equals(season.Id)))
                {
                    if (state.FindStored(episode.Id) is not { Source: not null } && !state.IsGone(episode.Id))
                    {
                        var child = state.GetOrAdd(episode);
                        child.Set(((Episode)child.Item).SeasonName, season.Name, v => ((Episode)child.Item).SeasonName = v);
                    }
                }
            }
        }

        static bool IsSeriesChanged(PlanItem item)
            => item is { Item: Series series, Stored: Series stored }
                && (series.Name != stored.Name || series.PresentationUniqueKey != stored.PresentationUniqueKey || HasMoved(item));

        // The path also changes if a folder further out was moved, and the parent if the series has no folder.
        static bool HasMoved(PlanItem item)
            => !item.StoredParentId.Equals(item.Item.ParentId) || !string.Equals(item.StoredPath, item.Item.Path, StringComparison.Ordinal);

        static bool IsSeasonChanged(PlanItem item) => item is { Item: Season season, Stored: Season stored } && season.Name != stored.Name;

        bool IsUnplanned(BaseItem item) => state.FindStored(item.Id) is null && !state.IsGone(item.Id);

        bool HasNoPath(BaseItem item) => string.IsNullOrEmpty(item.Path) && !state.IsGone(item.Id);
    }

    // Whether an extra still belongs to what it did, although the scan has not found that. Not if it was moved away from there.
    private bool HasStoredOwner(PlanState state, PlanItem extra)
        => extra.Stored is { } stored
            && string.Equals(extra.StoredPath, extra.Item.Path, StringComparison.Ordinal)
            && !stored.OwnerId.Equals(Guid.Empty)
            && !state.IsGone(stored.OwnerId)
            && _storedItems.GetExistingIds([stored.OwnerId]).Count > 0;

    private void UpdateExtrasOfChangedOwners(PlanState state)
    {
        var owners = state.Items.Where(i => i is { IsWritten: true, Stored: not null, Source.MetadataChanged: true, Item.ExtraType: null }).ToDictionary(i => i.Id);
        foreach (var stored in _storedItems.GetOwned(owners.Keys).Where(i => i.ExtraType is not null && !state.IsGone(i.Id)))
        {
            OwnerMetadata.Copy(state.GetOrAdd(stored), owners[stored.OwnerId].Item);
        }
    }
}
