using System;
using System.Collections.Generic;
using System.Globalization;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation.Stored;

/// <summary>
/// Describes stored items like those that are found on disk, so that they can go through the next stages in the same way.
/// </summary>
internal static class StoredItemDescriber
{
    /// <summary>
    /// Gets the IDs of what an item is in.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>The IDs. They can be empty.</returns>
    public static Guid[] GetParentIds(BaseItem item) => item is Episode episode ? [item.ParentId, episode.SeasonId] : [item.ParentId];

    /// <summary>
    /// Describes an item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="parents">The stored items that it is in, by ID.</param>
    /// <returns>The description.</returns>
    public static IdentifiedItem Describe(BaseItem item, Dictionary<Guid, BaseItem> parents)
        => new()
        {
            Item = item,
            Container = IsContainer(item) ? CreateContainer(item, GetParent(item, parents)) : null,
            Containers = GetContainers(item, parents),
            ExistingItemId = item.Id
        };

    /// <summary>
    /// Checks whether an item is a library or one of its root folders, which have no metadata of their own.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns><c>true</c> if it is.</returns>
    public static bool IsLibraryFolder(BaseItem item) => item is AggregateFolder or UserRootFolder or ICollectionFolder || (item.GetType() == typeof(Folder) && item.IsTopParent);

    private static bool IsContainer(BaseItem item) => item is Folder and not Playlist;

    private static ContainerInfo CreateContainer(BaseItem item, BaseItem? parent)
    {
        var kind = GetKind(item);
        return new ContainerInfo
        {
            Key = CreateKey(item, kind),
            ParentKey = parent is null ? null : CreateKey(parent, GetKind(parent)),
            Item = item,
            ExistingItemId = item.Id
        };
    }

    private static ContainerKey CreateKey(BaseItem item, ContainerKind kind)
        => string.IsNullOrEmpty(item.Path) ? ContainerKey.FromNames(kind, item.Id.ToString("N", CultureInfo.InvariantCulture)) : ContainerKey.FromPath(kind, item.Path);

    private static ContainerKind GetKind(BaseItem item)
        => item switch
        {
            Series => ContainerKind.Series,
            Season => ContainerKind.Season,
            MusicArtist => ContainerKind.MusicArtist,
            MusicAlbum => ContainerKind.MusicAlbum,
            BoxSet => ContainerKind.BoxSet,
            PhotoAlbum => ContainerKind.PhotoAlbum,
            _ => ContainerKind.Folder
        };

    private static List<ContainerInfo> GetContainers(BaseItem item, Dictionary<Guid, BaseItem> stored)
    {
        var containers = new List<BaseItem>();
        for (var parent = GetParent(item, stored); parent is not null; parent = GetParent(parent, stored))
        {
            containers.Insert(0, parent);
        }

        // The season of an episode without a season folder is not its parent, and neither is a series without a folder.
        if (item is Episode episode && !containers.Exists(c => c is Season) && stored.GetValueOrDefault(episode.SeasonId) is Season season)
        {
            if (!containers.Exists(c => c is Series) && GetParent(season, stored) is Series series)
            {
                containers.Add(series);
            }

            containers.Add(season);
        }

        return containers.ConvertAll(c => CreateContainer(c, GetParent(c, stored)));
    }

    private static BaseItem? GetParent(BaseItem item, Dictionary<Guid, BaseItem> stored)
        => stored.GetValueOrDefault(item.ParentId) is { } parent && IsContainer(parent) && !IsLibraryFolder(parent) ? parent : null;
}
