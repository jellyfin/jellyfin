using System;
using System.Collections.Generic;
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
    /// Gets the carrier to write. For deletes this is the item as it is stored.
    /// </summary>
    public BaseItem? Item { get; init; }

    /// <summary>
    /// Gets the item as it was stored before, for an update or a move of something that a scan found. It must not be changed.
    /// </summary>
    public BaseItem? Previous { get; init; }

    /// <summary>
    /// Gets the enriched data the item came from. <c>null</c> for deletes and for operations added by aggregators.
    /// </summary>
    public EnrichedItem? Source { get; init; }

    /// <summary>
    /// Gets the ID of the parent item after the write.
    /// </summary>
    public Guid? ParentId { get; init; }

    /// <summary>
    /// Gets the IDs of the libraries that the item is in. There is more than one if libraries share a folder. An item is also in the
    /// libraries of its parent, so this can be empty if they are the same.
    /// </summary>
    public IReadOnlyList<Guid> LibraryIds { get; init; } = [];

    /// <summary>
    /// Gets the previous path, for <see cref="PersistenceOperationKind.Move"/>.
    /// </summary>
    public string? PreviousPath { get; init; }

    /// <summary>
    /// Gets the ID of the item that takes over the playlist and collection entries and the user data of this one, if any. It
    /// is set for a deleted item that another one takes the place of, and for a video that became a version of another one.
    /// </summary>
    public Guid? ReplacementId { get; init; }

    /// <summary>
    /// Gets the keys that the data of users about the item is stored under, see <see cref="BaseItem.GetUserDataKeys"/>.
    /// A new item gets the data that was left by a deleted one with one of these keys.
    /// </summary>
    public IReadOnlyList<string> UserDataKeys { get; init; } = [];

    /// <summary>
    /// Gets the reason reported in <c>ItemUpdated</c> events and to metadata savers.
    /// </summary>
    public ItemUpdateType UpdateReason { get; init; } = ItemUpdateType.None;
}
