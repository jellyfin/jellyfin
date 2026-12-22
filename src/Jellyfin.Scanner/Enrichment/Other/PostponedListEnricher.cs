using System;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Leaves playlists and box sets as they were found that have a file which names what is in them. That can be anything in any library,
/// but whoever reads the file only finds what is stored. So they can only be enriched once everything else is.
/// </summary>
internal sealed class PostponedListEnricher
{
    private readonly StoredItemLoader _storedItems;
    private readonly PreloadedItems _preloadedItems;
    private readonly IFileSystem _fileSystem;
    private readonly IServerConfigurationManager _configurationManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="PostponedListEnricher"/> class.
    /// </summary>
    /// <param name="storedItems">Loads what is stored about a list.</param>
    /// <param name="preloadedItems">The items that were loaded in advance.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="configurationManager">The server configuration.</param>
    public PostponedListEnricher(StoredItemLoader storedItems, PreloadedItems preloadedItems, IFileSystem fileSystem, IServerConfigurationManager configurationManager)
    {
        _storedItems = storedItems;
        _preloadedItems = preloadedItems;
        _fileSystem = fileSystem;
        _configurationManager = configurationManager;
    }

    /// <summary>
    /// Leaves an item as it was found if it is such a list.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>The list, or <c>null</c> if the item can be enriched right away.</returns>
    public EnrichedItem? Enrich(IdentifiedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.Item is not Folder found
            || found is not (Playlist or BoxSet)
            || !LinkedChildren.AreDefinedByFile(found, _fileSystem, _configurationManager.ApplicationPaths.DataPath))
        {
            return null;
        }

        // If this scan does not get to it, the next one does: a new list has never been refreshed, and a known one keeps the date of
        // its old file.
        var list = _storedItems.Load<Folder>(item).Item;
        return new EnrichedItem
        {
            Source = item,
            Item = list,
            People = _preloadedItems.TryGet(item, out var stored) ? stored.People : [],
            Images = list.ImageInfos
        };
    }
}
