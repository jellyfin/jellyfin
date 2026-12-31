using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Providers.Manager;

/// <summary>
/// Derives metadata of a folder from its children.
/// </summary>
public static class ChildMetadata
{
    /// <summary>
    /// Sets the runtime of a folder to that of everything in it.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <param name="children">The children, at any depth.</param>
    /// <returns>What changed.</returns>
    public static ItemUpdateType UpdateCumulativeRunTimeTicks(Folder folder, IReadOnlyList<BaseItem> children)
    {
        if (folder.SupportsCumulativeRunTimeTicks)
        {
            long ticks = 0;

            foreach (var child in children)
            {
                if (!child.IsFolder)
                {
                    ticks += child.RunTimeTicks ?? 0;
                }
            }

            if (!folder.RunTimeTicks.HasValue || folder.RunTimeTicks.Value != ticks)
            {
                folder.RunTimeTicks = ticks;
                return ItemUpdateType.MetadataImport;
            }
        }

        return ItemUpdateType.None;
    }

    /// <summary>
    /// Sets the date of the newest item in a folder.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <param name="children">The children, at any depth.</param>
    /// <returns>What changed.</returns>
    public static ItemUpdateType UpdateDateLastMediaAdded(Folder folder, IReadOnlyList<BaseItem> children)
    {
        var updateType = ItemUpdateType.None;

        if (folder.SupportsDateLastMediaAdded)
        {
            var dateLastMediaAdded = DateTime.MinValue;
            var any = false;

            foreach (var child in children)
            {
                // Exclude any folders and virtual items since they are only placeholders
                if (!child.IsFolder && !child.IsVirtualItem)
                {
                    var childDateCreated = child.DateCreated;
                    if (childDateCreated > dateLastMediaAdded)
                    {
                        dateLastMediaAdded = childDateCreated;
                    }

                    any = true;
                }
            }

            if ((!folder.DateLastMediaAdded.HasValue && any) || folder.DateLastMediaAdded != dateLastMediaAdded)
            {
                folder.DateLastMediaAdded = dateLastMediaAdded;
                updateType = ItemUpdateType.MetadataImport;
            }
        }

        return updateType;
    }

    /// <summary>
    /// Sets the premiere date and year to the earliest among the children.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="children">The children, at any depth.</param>
    /// <returns>What changed.</returns>
    public static ItemUpdateType UpdatePremiereDate(BaseItem item, IReadOnlyList<BaseItem> children)
    {
        var updateType = ItemUpdateType.None;

        if (children.Count == 0)
        {
            return updateType;
        }

        var date = children.Select(i => i.PremiereDate ?? DateTime.MaxValue).Min();

        var originalPremiereDate = item.PremiereDate;
        var originalProductionYear = item.ProductionYear;

        if (date > DateTime.MinValue && date < DateTime.MaxValue)
        {
            item.PremiereDate = date;
            item.ProductionYear = date.Year;
        }
        else
        {
            var year = children.Select(i => i.ProductionYear ?? 0).Min();

            if (year > 0)
            {
                item.ProductionYear = year;
            }
        }

        if ((originalPremiereDate ?? DateTime.MinValue) != (item.PremiereDate ?? DateTime.MinValue)
            || (originalProductionYear ?? -1) != (item.ProductionYear ?? -1))
        {
            updateType |= ItemUpdateType.MetadataEdit;
        }

        return updateType;
    }

    /// <summary>
    /// Sets the genres to those of the children.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="children">The children, at any depth.</param>
    /// <returns>What changed.</returns>
    public static ItemUpdateType UpdateGenres(BaseItem item, IReadOnlyList<BaseItem> children)
    {
        var updateType = ItemUpdateType.None;

        if (!item.LockedFields.Contains(MetadataField.Genres))
        {
            var currentList = item.Genres;

            item.Genres = children.SelectMany(i => i.Genres)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (currentList.Length != item.Genres.Length || !currentList.Order().SequenceEqual(item.Genres.Order(), StringComparer.OrdinalIgnoreCase))
            {
                updateType |= ItemUpdateType.MetadataEdit;
            }
        }

        return updateType;
    }

    /// <summary>
    /// Sets the studios to those of the children.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="children">The children, at any depth.</param>
    /// <returns>What changed.</returns>
    public static ItemUpdateType UpdateStudios(BaseItem item, IReadOnlyList<BaseItem> children)
    {
        var updateType = ItemUpdateType.None;

        if (!item.LockedFields.Contains(MetadataField.Studios))
        {
            var currentList = item.Studios;

            item.Studios = children.SelectMany(i => i.Studios)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (currentList.Length != item.Studios.Length || !currentList.Order().SequenceEqual(item.Studios.Order(), StringComparer.OrdinalIgnoreCase))
            {
                updateType |= ItemUpdateType.MetadataEdit;
            }
        }

        return updateType;
    }

    /// <summary>
    /// Sets the official rating to that of the children.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="children">The children, at any depth.</param>
    /// <returns>What changed.</returns>
    public static ItemUpdateType UpdateOfficialRating(BaseItem item, IReadOnlyList<BaseItem> children)
    {
        var updateType = ItemUpdateType.None;

        if (!item.LockedFields.Contains(MetadataField.OfficialRating))
        {
            if (item.UpdateRatingToItems(children))
            {
                updateType |= ItemUpdateType.MetadataEdit;
            }
        }

        return updateType;
    }
}
