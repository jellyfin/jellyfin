using System;
using Jellyfin.Database.Implementations.Enums;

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
    /// Gets a value indicating whether the job may run outside the times that are set for the scheduled task of its type.
    /// </summary>
    public bool IgnoresSchedule { get; init; }

    /// <summary>
    /// Gets a value indicating whether what was made for the item before is made again, because somebody asked for that. Otherwise
    /// a job only makes what is missing.
    /// </summary>
    public bool ReplaceExisting { get; init; }

    /// <summary>
    /// Gets the correlation ID of the scan that enqueued the job, if any. It means that the file is new or was modified,
    /// so what was made from the file before is out of date and earlier failures no longer count.
    /// </summary>
    public Guid? CorrelationId { get; init; }
}
