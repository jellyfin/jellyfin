using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Sets back the date at which the last episode was added to a series, if that episode is gone. Series are sorted by it.
/// </summary>
/// <remarks>
/// Stage 2.5 only moves the date forward, for the new files that it knows. What is left after a deletion is only known here.
/// </remarks>
internal sealed class NewestMediaUpdater
{
    private readonly StoredItems _storedItems;

    /// <summary>
    /// Initializes a new instance of the <see cref="NewestMediaUpdater"/> class.
    /// </summary>
    /// <param name="storedItems">The stored items.</param>
    public NewestMediaUpdater(StoredItems storedItems)
    {
        _storedItems = storedItems;
    }

    /// <summary>
    /// Updates the series of a plan, and those of the episodes that it deletes.
    /// </summary>
    /// <param name="state">The state of the plan, with everything else decided.</param>
    /// <param name="isFullScan">Whether all files of a series are in the plan. An episode can also have been deleted without a scan.</param>
    public void Update(PlanState state, bool isFullScan)
    {
        var deleted = GetNewestDates(state.Deleted);
        var planned = isFullScan ? GetNewestDates(state.Items.Where(i => i.IsWritten).Select(i => i.Item)) : [];
        if (deleted.Count + planned.Count == 0)
        {
            return;
        }

        var stored = _storedItems.GetByIds(deleted.Keys.Where(id => state.FindStored(id) is null && !state.IsGone(id)));
        var series = deleted.Keys.Concat(planned.Keys).Distinct()
            .Select(id => state.FindStored(id)?.Item ?? stored.GetValueOrDefault(id))
            .OfType<Series>()
            .Where(s => !state.IsGone(s.Id) && (deleted.GetValueOrDefault(s.Id) >= s.DateLastMediaAdded || (planned.TryGetValue(s.Id, out var date) && date < s.DateLastMediaAdded)))
            .ToList();
        var episodes = _storedItems.GetEpisodes(series.Select(s => s.Id));
        foreach (var item in series)
        {
            var left = episodes[item.Id].Where(e => !state.IsGone(e.Id) && state.FindStored(e.Id) is null)
                .Concat(state.Items.Where(i => i.IsWritten && i.Item is Episode episode && episode.SeriesId.Equals(item.Id)).Select(i => i.Item));
            if (GetNewestDates(left).TryGetValue(item.Id, out var date) && date != item.DateLastMediaAdded)
            {
                var planItem = state.GetOrAdd(item);
                planItem.Set(item.DateLastMediaAdded, date, v => ((Series)planItem.Item).DateLastMediaAdded = v);
            }
        }
    }

    // Missing episodes have a date too, but there is nothing to watch.
    private static Dictionary<Guid, DateTime> GetNewestDates(IEnumerable<BaseItem> items)
        => items
            .OfType<Episode>()
            .Where(e => !e.IsVirtualItem && e.ExtraType is null && !e.SeriesId.Equals(Guid.Empty))
            .GroupBy(e => e.SeriesId)
            .ToDictionary(g => g.Key, g => g.Max(e => e.DateCreated));
}
