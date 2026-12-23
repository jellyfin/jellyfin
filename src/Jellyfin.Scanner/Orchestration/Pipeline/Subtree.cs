using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Scanner.Persistence;
using Jellyfin.Scanner.Persistence.Planning;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// What is written in one transaction: a container with everything in it that the scan has to look at, or a few small ones.
/// A plain folder directly in the library is written on its own, before what is in it.
/// </summary>
internal sealed class Subtree
{
    /// <summary>
    /// Gets the ID of the library.
    /// </summary>
    public required Guid LibraryId { get; init; }

    /// <summary>
    /// Gets the parts that do not depend on each other.
    /// </summary>
    public IReadOnlyList<SubtreePart<ScanItem>> Parts { get; init; } = [];

    /// <summary>
    /// Gets the files of the library that are gone. They are shared by all subtrees of the library: a file that was moved is
    /// taken out when the subtree with its new place is written.
    /// </summary>
    public RemovedFiles RemovedFiles { get; init; } = new();

    /// <summary>
    /// Gets a value indicating whether this is the last subtree of the library, with which the rest of
    /// <see cref="RemovedFiles"/> is deleted.
    /// </summary>
    public bool IsLastOfLibrary { get; init; }

    /// <summary>
    /// Gets the number of items.
    /// </summary>
    public int ItemCount => Parts.Sum(p => p.Containers.Count + p.Items.Count);

    /// <summary>
    /// Creates the subtrees of a library, divided in the way that Stage 4 wants to store them.
    /// </summary>
    /// <param name="libraryId">The ID of the library.</param>
    /// <param name="containers">The containers.</param>
    /// <param name="items">The other items.</param>
    /// <param name="removedFiles">The files of the library that are gone.</param>
    /// <returns>The subtrees.</returns>
    public static IEnumerable<Subtree> Create(Guid libraryId, IReadOnlyCollection<ScanItem> containers, IReadOnlyCollection<ScanItem> items, RemovedFiles removedFiles)
        => SubtreeDivider.Divide(containers, items, i => i.Source, removedFiles.GetAll())
            .Select(parts => new Subtree { LibraryId = libraryId, Parts = parts, RemovedFiles = removedFiles });

    /// <summary>
    /// Creates the subtrees for stored items, which can be from several libraries.
    /// </summary>
    /// <param name="containers">The containers.</param>
    /// <param name="items">The other items.</param>
    /// <returns>The subtrees, one library after the other.</returns>
    public static IEnumerable<Subtree> Create(IReadOnlyCollection<ScanItem> containers, IReadOnlyCollection<ScanItem> items)
        => containers.Concat(items).Select(i => i.Context.Root.LibraryId).Distinct().ToList().SelectMany(id => Create(
            id,
            containers.Where(c => c.Context.Root.LibraryId.Equals(id)).ToList(),
            items.Where(i => i.Context.Root.LibraryId.Equals(id)).ToList(),
            new RemovedFiles()));
}
