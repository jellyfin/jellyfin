using System.Collections.Generic;
using System.Linq;
using Jellyfin.Scanner.Enrichment;
using Jellyfin.Scanner.Enrichment.Other;
using Jellyfin.Scanner.Orchestration.Modes;
using Jellyfin.Scanner.Persistence;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Holds back the playlists and box sets that have a file which names what is in them. That can be anything in any library, but
/// whoever reads the file only finds what is stored. So Stage 4 gets such a list as it was found at first, and at the end of the
/// scan, when everything else is stored, the list goes through Stages 3 and 4.
/// </summary>
internal sealed class UnreadLists
{
    private readonly StoredItemLoader _storedItems;
    private readonly PreloadedItems _preloadedItems;
    private readonly StoredItemReader _reader;
    private readonly IFileSystem _fileSystem;
    private readonly IServerConfigurationManager _configurationManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="UnreadLists"/> class.
    /// </summary>
    /// <param name="storedItems">Loads what is stored about a list.</param>
    /// <param name="preloadedItems">The items that were loaded in advance.</param>
    /// <param name="reader">Reads the lists from the database at the end.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="configurationManager">The server configuration.</param>
    public UnreadLists(
        StoredItemLoader storedItems,
        PreloadedItems preloadedItems,
        StoredItemReader reader,
        IFileSystem fileSystem,
        IServerConfigurationManager configurationManager)
    {
        _storedItems = storedItems;
        _preloadedItems = preloadedItems;
        _reader = reader;
        _fileSystem = fileSystem;
        _configurationManager = configurationManager;
    }

    /// <summary>
    /// Holds back an item if it is such a list.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="run">The scan.</param>
    /// <returns>What Stage 4 gets for now, or <c>null</c> if the item can be enriched.</returns>
    public EnrichedItem? HoldBack(ScanItem item, ScanRun run)
    {
        if (run.IsEverythingStored
            || item.Source.Item is not Folder found
            || found is not (Playlist or BoxSet)
            || !LinkedChildren.AreDefinedByFile(found, _fileSystem, _configurationManager.ApplicationPaths.DataPath))
        {
            return null;
        }

        // If this scan does not get to it, the next one does: a new list has never been refreshed, and a known one keeps the date of
        // its old file.
        var list = _storedItems.Load<Folder>(item.Source).Item;
        run.UnreadLists.Enqueue((list, item.Context));
        return new EnrichedItem
        {
            Source = item.Source,
            Item = list,
            People = _preloadedItems.TryGet(item.Source, out var stored) ? stored.People : [],
            Images = list.ImageInfos
        };
    }

    /// <summary>
    /// Gets the lists that were held back. Everything else has to be stored by then.
    /// </summary>
    /// <param name="run">The scan.</param>
    /// <returns>The lists as they are stored.</returns>
    public IEnumerable<Subtree> Take(ScanRun run)
    {
        run.IsEverythingStored = true;

        // Stage 4 has given them their final IDs. A list is there twice if the folder of one library is inside that of another one.
        var contexts = run.UnreadLists.DistinctBy(l => l.List.Id).ToDictionary(l => l.List.Id, l => l.Context);
        var (containers, items) = _reader.Read(contexts.Keys, l => contexts[l.Id]);
        return contexts.Values.Select(c => c.Root.LibraryId).Distinct().SelectMany(id => Subtree.Create(
            id,
            containers.Where(c => c.Context.Root.LibraryId.Equals(id)).ToList(),
            items.Where(i => i.Context.Root.LibraryId.Equals(id)).ToList(),
            new RemovedFiles()));
    }
}
