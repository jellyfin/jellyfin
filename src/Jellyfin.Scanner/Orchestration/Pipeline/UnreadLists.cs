using System.Collections.Generic;
using System.Linq;
using Jellyfin.Scanner.Enrichment.Other;
using Jellyfin.Scanner.Orchestration.Modes;
using Jellyfin.Scanner.Persistence;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Remembers the playlists and box sets that cannot be enriched yet. Stage 4 gets each of them as it was found at first, and at the end
/// of the scan, when everything else is stored, it goes through Stages 3 and 4.
/// </summary>
internal sealed class UnreadLists
{
    private readonly PostponedListEnricher _enricher;
    private readonly StoredItemReader _reader;

    /// <summary>
    /// Initializes a new instance of the <see cref="UnreadLists"/> class.
    /// </summary>
    /// <param name="enricher">Tells which lists have to wait.</param>
    /// <param name="reader">Reads the lists from the database at the end.</param>
    public UnreadLists(PostponedListEnricher enricher, StoredItemReader reader)
    {
        _enricher = enricher;
        _reader = reader;
    }

    /// <summary>
    /// Holds back an item if it is such a list.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="run">The scan.</param>
    /// <returns>What Stage 4 gets for now, or <c>null</c> if the item can be enriched.</returns>
    public EnrichedItem? HoldBack(ScanItem item, ScanRun run)
    {
        if (run.IsEverythingStored || _enricher.Enrich(item.Source) is not { } list)
        {
            return null;
        }

        run.UnreadLists.Enqueue((list.Item, item.Context));
        return list;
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
