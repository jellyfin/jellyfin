using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Scanning.Model;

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
    /// Gets the containers, the outermost first.
    /// </summary>
    public IReadOnlyList<ScanItem> Containers { get; init; } = [];

    /// <summary>
    /// Gets the other items.
    /// </summary>
    public IReadOnlyList<ScanItem> Items { get; init; } = [];

    /// <summary>
    /// Gets the parts that do not depend on each other, if there is more than one. If the whole cannot be stored, they are tried
    /// one by one.
    /// </summary>
    public IReadOnlyList<Subtree> Parts { get; init; } = [];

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
    public int ItemCount => Containers.Count + Items.Count;
}
