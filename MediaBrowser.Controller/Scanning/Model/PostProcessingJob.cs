using System;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// One unit of Stage 5 work for one item.
/// </summary>
public sealed record PostProcessingJob
{
    /// <summary>
    /// Gets the ID of the job. Assigned by the queue; <see cref="Guid.Empty"/> before the job is enqueued.
    /// </summary>
    public Guid Id { get; init; }

    /// <summary>
    /// Gets the item the job works on.
    /// </summary>
    public required Guid ItemId { get; init; }

    /// <summary>
    /// Gets the job type. See <see cref="PostProcessingJobTypes"/>.
    /// </summary>
    public required string JobType { get; init; }

    /// <summary>
    /// Gets the priority. Higher runs first.
    /// </summary>
    public int Priority { get; init; }

    /// <summary>
    /// Gets how many times the job has been attempted.
    /// </summary>
    public int Attempts { get; init; }

    /// <summary>
    /// Gets the state.
    /// </summary>
    public PostProcessingJobState State { get; init; } = PostProcessingJobState.Pending;

    /// <summary>
    /// Gets the correlation ID of the scan that enqueued the job, if any.
    /// </summary>
    public Guid? CorrelationId { get; init; }
}
