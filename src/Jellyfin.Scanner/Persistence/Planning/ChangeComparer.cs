using System;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Compares what the plan itself sets on an item. What Stage 3 changed is known from there.
/// </summary>
internal static class ChangeComparer
{
    /// <summary>
    /// Checks whether an item has to be written.
    /// </summary>
    /// <param name="planItem">The item.</param>
    /// <returns><c>true</c> if it differs from what is stored.</returns>
    public static bool HasChanged(PlanItem planItem)
    {
        if (planItem.IsOutdated)
        {
            return planItem.IsChanged;
        }

        if (planItem.IsChanged || planItem.Source is { MetadataChanged: true } or { ImagesChanged: true } or { WasFileModified: true } or { WasProbed: true })
        {
            return true;
        }

        var item = planItem.Item;
        var stored = planItem.Stored!;
        return !ReferenceEquals(item, stored)
            && (!string.Equals(item.Path, stored.Path, StringComparison.Ordinal)
                || !string.Equals(item.Name, stored.Name, StringComparison.Ordinal)
                || !item.ParentId.Equals(stored.ParentId)
                || !item.OwnerId.Equals(stored.OwnerId)
                || item.ExtraType != stored.ExtraType
                || !string.Equals(item.PresentationUniqueKey, stored.PresentationUniqueKey, StringComparison.Ordinal)
                || (item as Folder)?.DateLastMediaAdded != (stored as Folder)?.DateLastMediaAdded
                || HasSeriesChanged(item as IHasSeries, stored as IHasSeries)
                || HasVersionsChanged(item as Video, stored as Video));
    }

    private static bool HasSeriesChanged(IHasSeries? item, IHasSeries? stored)
        => item is not null
            && stored is not null
            && (!item.SeriesId.Equals(stored.SeriesId)
                || !string.Equals(item.SeriesName, stored.SeriesName, StringComparison.Ordinal)
                || !string.Equals(item.SeriesPresentationUniqueKey, stored.SeriesPresentationUniqueKey, StringComparison.Ordinal)
                || !Nullable.Equals((item as Episode)?.SeasonId, (stored as Episode)?.SeasonId)
                || !string.Equals((item as Episode)?.SeasonName, (stored as Episode)?.SeasonName, StringComparison.Ordinal));

    private static bool HasVersionsChanged(Video? item, Video? stored)
        => item is not null
            && stored is not null
            && (!Nullable.Equals(item.PrimaryVersionId, stored.PrimaryVersionId)
                || !item.LocalAlternateVersions.SequenceEqual(stored.LocalAlternateVersions, StringComparer.Ordinal)
                || !item.AdditionalParts.SequenceEqual(stored.AdditionalParts, StringComparer.Ordinal)
                || !item.LinkedAlternateVersions.Select(l => l.ItemId).SequenceEqual(stored.LinkedAlternateVersions.Select(l => l.ItemId)));
}
