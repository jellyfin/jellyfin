using System;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// One write in a <see cref="PersistencePlan"/>.
/// </summary>
public sealed record PersistenceOperation
{
    /// <summary>
    /// Gets the kind of write.
    /// </summary>
    public required PersistenceOperationKind Kind { get; init; }

    /// <summary>
    /// Gets the ID of the item written. For inserts this is the ID the new item will have.
    /// </summary>
    public required Guid ItemId { get; init; }

    /// <summary>
    /// Gets the carrier to write. <c>null</c> for deletes.
    /// </summary>
    public BaseItem? Item { get; init; }

    /// <summary>
    /// Gets the enriched data the item came from. <c>null</c> for deletes and for operations added by aggregators.
    /// </summary>
    public EnrichedItem? Source { get; init; }

    /// <summary>
    /// Gets the ID of the parent item after the write.
    /// </summary>
    public Guid? ParentId { get; init; }

    /// <summary>
    /// Gets the previous path, for <see cref="PersistenceOperationKind.Move"/>.
    /// </summary>
    public string? PreviousPath { get; init; }

    /// <summary>
    /// Gets the reason reported in <c>ItemUpdated</c> events and to metadata savers.
    /// </summary>
    public ItemUpdateType UpdateReason { get; init; } = ItemUpdateType.None;
}
