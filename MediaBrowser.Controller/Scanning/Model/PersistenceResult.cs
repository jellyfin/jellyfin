using System;
using System.Collections.Generic;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// The outcome of applying a <see cref="PersistencePlan"/>.
/// </summary>
public sealed record PersistenceResult
{
    /// <summary>
    /// Gets the plan that was applied.
    /// </summary>
    public required PersistencePlan Plan { get; init; }

    /// <summary>
    /// Gets a value indicating whether the transaction was committed. When <c>false</c>, nothing in the plan was written.
    /// </summary>
    public bool Committed { get; init; }

    /// <summary>
    /// Gets the number of post-processing jobs that wait because of the plan. Fewer than its follow-up jobs if the queue
    /// left some out, and none if it failed.
    /// </summary>
    public int QueuedJobs { get; init; }

    /// <summary>
    /// Gets the IDs of the inserted items.
    /// </summary>
    public IReadOnlyList<Guid> Inserted { get; init; } = [];

    /// <summary>
    /// Gets the IDs of the updated items.
    /// </summary>
    public IReadOnlyList<Guid> Updated { get; init; } = [];

    /// <summary>
    /// Gets the IDs of the moved items.
    /// </summary>
    public IReadOnlyList<Guid> Moved { get; init; } = [];

    /// <summary>
    /// Gets the IDs of the deleted items.
    /// </summary>
    public IReadOnlyList<Guid> Deleted { get; init; } = [];

    /// <summary>
    /// Gets the error that caused a rollback, if any.
    /// </summary>
    public Exception? Error { get; init; }
}
