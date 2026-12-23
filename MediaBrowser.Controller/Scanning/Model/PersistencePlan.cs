using System;
using System.Collections.Generic;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// The writes for one container subtree, ordered top-down (library, container, item, extras).
/// The executor applies a plan in one transaction.
/// </summary>
public sealed record PersistencePlan
{
    /// <summary>
    /// Gets the library the plan belongs to.
    /// </summary>
    public required Guid LibraryId { get; init; }

    /// <summary>
    /// Gets the correlation ID of the scan.
    /// </summary>
    public Guid CorrelationId { get; init; }

    /// <summary>
    /// Gets the root container of the subtree, or <c>null</c> for items that sit directly in the library.
    /// </summary>
    public ContainerKey? SubtreeRoot { get; init; }

    /// <summary>
    /// Gets the operations, in the order they must be applied.
    /// </summary>
    public IReadOnlyList<PersistenceOperation> Operations { get; init; } = [];

    /// <summary>
    /// Gets the stored items that get what users did with the deleted ones, with the keys of their user data. New items, and those that
    /// are refreshed for the first time, get what was left under their keys anyway. All others keep what they have.
    /// </summary>
    public IReadOnlyList<(Guid ItemId, IReadOnlyList<string> Keys)> UserDataHeirs { get; init; } = [];

    /// <summary>
    /// Gets the stored items that were looked at. Those without an operation only get <see cref="CheckedUtc"/> as the date they were
    /// saved. Otherwise an edited metadata file that changes nothing would be read in every scan.
    /// </summary>
    public IReadOnlyList<Guid> CheckedItems { get; init; } = [];

    /// <summary>
    /// Gets when the scan started to look at <see cref="CheckedItems"/>, in UTC.
    /// </summary>
    public DateTime CheckedUtc { get; init; }

    /// <summary>
    /// Gets the items that have to go through Stage 3 again. Somebody else has saved them since Stage 3 loaded them, for example a user
    /// who edited them. What Stage 3 changed is not in the plan, because it would undo that. Or they are in a container that was
    /// identified as something else since then. Those that are new are in the plan, but not up to date.
    /// </summary>
    public IReadOnlyList<Guid> OutdatedItems { get; init; } = [];

    /// <summary>
    /// Gets the post-processing jobs to enqueue once the plan has been committed.
    /// </summary>
    public IReadOnlyList<PostProcessingJob> FollowUpJobs { get; init; } = [];

    /// <summary>
    /// Gets a value indicating whether the plan contains no operations.
    /// </summary>
    public bool IsEmpty => Operations.Count == 0;
}
