using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Scanner.Orchestration.Modes;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Items that somebody else has saved while a scan worked on them, for example a user who edited them, and what is in a container that
/// was identified as something else. Stage 4 keeps what they saved and leaves out what Stage 3 had made of the older state. Afterwards
/// they go through Stages 3 and 4 again, with what is stored now.
/// </summary>
internal sealed class OutdatedItems
{
    private readonly StoredItemReader _reader;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutdatedItems"/> class.
    /// </summary>
    /// <param name="reader">Reads the items from the database again.</param>
    public OutdatedItems(StoredItemReader reader)
    {
        _reader = reader;
    }

    /// <summary>
    /// Takes the items that have waited so far.
    /// </summary>
    /// <param name="run">The scan.</param>
    /// <returns>The items as they are stored now. Those that were deleted in the meantime are left out.</returns>
    public IEnumerable<Subtree> Take(ScanRun run)
    {
        var waiting = new Dictionary<Guid, ScanItem>();
        while (run.OutdatedItems.TryDequeue(out var item))
        {
            waiting[item.Source.Item.Id] = item;
        }

        var (containers, items) = _reader.Read(waiting.Keys, i => waiting[i.Id].Context);
        return Subtree.Create(containers, items.ConvertAll(Update));

        // Stage 3 loads the item of a file itself, and has to know what Stages 1 and 2 found out about the file. What the file is in was
        // loaded earlier, and can be outdated as well. For a file that was new, all of that is stored by now.
        ScanItem Update(ScanItem stored)
        {
            var found = waiting[stored.Source.Item.Id].Source;
            return found.File is null || found.ExistingItemId is null ? stored : stored with { Source = found with { Containers = stored.Source.Containers } };
        }
    }
}
