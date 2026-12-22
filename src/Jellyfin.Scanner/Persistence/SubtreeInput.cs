using System;
using System.Collections.Generic;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence;

/// <summary>
/// What Stage 4 stores at once.
/// </summary>
internal sealed record SubtreeInput
{
    /// <summary>
    /// Gets the ID of the library.
    /// </summary>
    public required Guid LibraryId { get; init; }

    /// <summary>
    /// Gets the parts, as <see cref="SubtreeDivider"/> has put them together.
    /// </summary>
    public required IReadOnlyList<SubtreePart<EnrichedItem>> Parts { get; init; }

    /// <summary>
    /// Gets when Stage 3 started with the items, in UTC.
    /// </summary>
    public required DateTime StartedUtc { get; init; }

    /// <summary>
    /// Gets the files of the library that are gone. A file that turns out to be moved is taken out.
    /// </summary>
    public required RemovedFiles RemovedFiles { get; init; }

    /// <summary>
    /// Gets a value indicating whether everything else in the library is stored, so that what is left in <see cref="RemovedFiles"/>
    /// can be deleted.
    /// </summary>
    public required bool IsLastOfLibrary { get; init; }

    /// <summary>
    /// Gets the IDs of the files and folders that the scan has added so far. Those that are added now are added to it.
    /// </summary>
    public required List<Guid> AddedItems { get; init; }
}
