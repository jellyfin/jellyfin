using System;
using System.Collections.Generic;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// What the orchestrator hands to the <see cref="IPersistencePlanner"/>: one complete container subtree.
/// </summary>
public sealed record PersistenceInput
{
    /// <summary>
    /// Gets the library the subtree belongs to.
    /// </summary>
    public required Guid LibraryId { get; init; }

    /// <summary>
    /// Gets the root container of the subtree, or <c>null</c> for items that sit directly in the library.
    /// </summary>
    public ContainerKey? SubtreeRoot { get; init; }

    /// <summary>
    /// Gets the containers of the subtree, outermost first.
    /// </summary>
    public IReadOnlyList<EnrichedItem> Containers { get; init; } = [];

    /// <summary>
    /// Gets the leaf items of the subtree.
    /// </summary>
    public IReadOnlyList<EnrichedItem> Items { get; init; } = [];

    /// <summary>
    /// Gets the files the delta reported as removed in this subtree.
    /// </summary>
    public IReadOnlyList<ScannedFile> RemovedFiles { get; init; } = [];

    /// <summary>
    /// Gets removed files from elsewhere in the library. New files of this subtree can turn out to be one of them that was moved.
    /// The planner must not delete the others.
    /// </summary>
    public IReadOnlyList<ScannedFile> MovableFiles { get; init; } = [];

    /// <summary>
    /// Gets the IDs of the items that the scan has added so far, in all libraries. One of them can have the place of an item whose
    /// file is gone.
    /// </summary>
    public IReadOnlyList<Guid> AddedItems { get; init; } = [];

    /// <summary>
    /// Gets when Stage 3 started with the subtree, in UTC, or <c>null</c> if that does not matter. A stored item that was refreshed since
    /// then was looked at, even if there is nothing to write for it.
    /// </summary>
    public DateTime? StartedUtc { get; init; }

    /// <summary>
    /// Gets a value indicating whether the library root was reachable. When <c>false</c> the planner must not delete anything.
    /// </summary>
    public bool IsLibraryRootReachable { get; init; } = true;
}
