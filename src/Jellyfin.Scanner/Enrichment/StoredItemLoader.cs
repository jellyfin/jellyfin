using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;
using VideoItem = MediaBrowser.Controller.Entities.Video;

namespace Jellyfin.Scanner.Enrichment;

/// <summary>
/// Gets the item to enrich. Stage 2.5 describes a file as it is on disk, so for a known file everything else that is
/// stored about it, such as earlier metadata and what the user edited, has to be added.
/// </summary>
internal sealed class StoredItemLoader
{
    private static readonly Dictionary<string, VideoItem> _noFiles = [];

    private readonly ILibraryManager _libraryManager;
    private readonly PreloadedItems _preloadedItems;
    private readonly IServerConfigurationManager _configurationManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="StoredItemLoader"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="preloadedItems">The items that were loaded in advance.</param>
    /// <param name="configurationManager">The server configuration.</param>
    public StoredItemLoader(ILibraryManager libraryManager, PreloadedItems preloadedItems, IServerConfigurationManager configurationManager)
    {
        _libraryManager = libraryManager;
        _preloadedItems = preloadedItems;
        _configurationManager = configurationManager;
    }

    /// <summary>
    /// Gets the item to enrich.
    /// </summary>
    /// <typeparam name="T">The type of the item.</typeparam>
    /// <param name="source">The identified item.</param>
    /// <returns>The item, and whether what was found on disk differs from what is stored.</returns>
    public (T Item, ItemUpdateType Changes) Load<T>(IdentifiedItem source)
        where T : BaseItem
    {
        var found = (T)source.Item;

        // Stage 2.5 already loads known containers.
        if (source.File is null || source.ExistingItemId is not { } id)
        {
            return (found, ItemUpdateType.None);
        }

        var item = _preloadedItems.TryGet(source, out var preloaded) ? preloaded.Item : Load(id);

        // The file can be something else than before, for example if the type of the library was changed.
        return item is T stored && stored.GetType() == found.GetType()
            ? (stored, Update(stored, found))
            : (found, ItemUpdateType.MetadataImport);
    }

    /// <summary>
    /// Gets what is stored in a container that the database has already.
    /// </summary>
    /// <param name="source">The identified container.</param>
    /// <returns>What is directly in it, loaded when it is read. <c>null</c> if the item has to load it itself.</returns>
    public IEnumerable<BaseItem>? GetChildren(IdentifiedItem source)
        => _preloadedItems.TryGet(source, out var preloaded) ? preloaded.Children : null;

    /// <summary>
    /// Gets the stored versions and parts of a video.
    /// </summary>
    /// <param name="source">The identified video.</param>
    /// <param name="paths">The paths of the versions and parts.</param>
    /// <returns>Those that are stored, by path. None for a new video, whose files are nearly always new as well.</returns>
    public IReadOnlyDictionary<string, VideoItem> GetOtherFiles(IdentifiedItem source, IEnumerable<string> paths)
        => source.ExistingItemId is null ? _noFiles
            : _preloadedItems.TryGet(source, out var preloaded) && preloaded.OtherFiles is { } files ? files
            : paths.Select(p => _libraryManager.FindByPath(p, false)).OfType<VideoItem>().DistinctBy(v => v.Path, IdentityKey.PathComparer).ToDictionary(v => v.Path, IdentityKey.PathComparer);

    /// <summary>
    /// Gets the stored episodes of a season.
    /// </summary>
    /// <param name="run">The state of the enrichment.</param>
    /// <param name="season">The season.</param>
    /// <returns>The episodes, including specials that were aired in the season if it shows them.</returns>
    public IEnumerable<BaseItem> GetEpisodes(EnrichmentRun run, Season season)
    {
        // Series that are grouped share their episodes, also with other libraries.
        if (!run.Options.LibraryOptions.EnableAutomaticSeriesGrouping
            && _preloadedItems.TryGet(run.Source, out var preloaded)
            && preloaded.Episodes is { } episodes)
        {
            return Series.FilterEpisodesBySeason(episodes, season, _configurationManager.Configuration.DisplaySpecialsWithinSeasons);
        }

        return season.GetEpisodes();
    }

    /// <summary>
    /// Updates a stored item with what was found on disk.
    /// </summary>
    /// <param name="stored">The stored item.</param>
    /// <param name="found">The item as it is on disk.</param>
    /// <returns>What differed.</returns>
    public static ItemUpdateType Update(BaseItem stored, BaseItem found)
    {
        var changes = stored.UpdateFromResolvedItem(found);

        changes |= Update(stored.Path, found.Path, v => stored.Path = v);

        // Only the file name says whether a file is a stub. A stub that is stored as a video would be probed in every scan.
        if (stored is VideoItem storedVideo && found is VideoItem foundVideo)
        {
            changes |= Update(storedVideo.IsPlaceHolder, foundVideo.IsPlaceHolder, v => storedVideo.IsPlaceHolder = v);
        }

        if (!stored.ParentId.Equals(found.ParentId))
        {
            // A book is named after its file or its folder, depending on what else is there. Any other name is from a provider.
            if (!stored.IsLocked && IsNamedAfterPath(stored))
            {
                changes |= Update(stored.Name, found.Name, v => stored.Name = v);
                changes |= Update(stored.IndexNumber, found.IndexNumber, v => stored.IndexNumber = v);
            }

            stored.ParentId = found.ParentId;
            changes |= ItemUpdateType.MetadataImport;
        }

        // The owner can still be unknown, because it is found after its extra.
        if (!found.OwnerId.Equals(default))
        {
            changes |= Update(stored.OwnerId, found.OwnerId, v => stored.OwnerId = v);
        }

        return changes;
    }

    private static bool IsNamedAfterPath(BaseItem item)
        => string.Equals(item.Name, Path.GetFileNameWithoutExtension(item.Path), StringComparison.Ordinal)
            || string.Equals(item.Name, Path.GetFileName(Path.GetDirectoryName(item.Path)), StringComparison.Ordinal);

    private static ItemUpdateType Update<T>(T stored, T found, Action<T> setValue)
    {
        if (Equals(stored, found))
        {
            return ItemUpdateType.None;
        }

        setValue(found);
        return ItemUpdateType.MetadataImport;
    }

    private BaseItem? Load(Guid id)
    {
        // Not GetItemById, which returns the instance that the rest of the server uses at the same time.
        var query = new InternalItemsQuery
        {
            ItemIds = [id],
            IncludeOwnedItems = true,
            IncludeAlternateVersions = true,
            GroupByPresentationUniqueKey = false,
            DtoOptions = new DtoOptions(true)
        };

        return _libraryManager.GetItemList(query) is [var item, ..] ? item : null;
    }
}
