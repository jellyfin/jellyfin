using System;
using Jellyfin.Database.Implementations.Enums;

namespace Jellyfin.Database.Implementations.Entities;

/// <summary>
/// Work that is left to do for an item after it was scanned.
/// </summary>
public class PostProcessingJobEntity
{
    /// <summary>
    /// Gets or sets the ID of the job.
    /// </summary>
    public required Guid Id { get; set; }

    /// <summary>
    /// Gets or sets the ID of the item the job works on.
    /// </summary>
    public required Guid ItemId { get; set; }

    /// <summary>
    /// Gets or sets the type of the job. An item has at most one job of each type.
    /// </summary>
    public required string JobType { get; set; }

    /// <summary>
    /// Gets or sets the priority. Higher runs first.
    /// </summary>
    public int Priority { get; set; }

    /// <summary>
    /// Gets or sets how many times the job was started.
    /// </summary>
    public int Attempts { get; set; }

    /// <summary>
    /// Gets or sets the state.
    /// </summary>
    public PostProcessingJobState State { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the job may run outside the times that are set for its type.
    /// </summary>
    public bool IgnoresSchedule { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether what was made for the item before is made again.
    /// </summary>
    public bool ReplaceExisting { get; set; }

    /// <summary>
    /// Gets or sets when the job was added.
    /// </summary>
    public DateTime DateCreated { get; set; }

    /// <summary>
    /// Gets or sets the time before which the job is not tried again.
    /// </summary>
    public DateTime? NotBefore { get; set; }

    /// <summary>
    /// Gets or sets the correlation ID of the scan that added the job, if any.
    /// </summary>
    public Guid? CorrelationId { get; set; }

    /// <summary>
    /// Gets or sets the item reference.
    /// </summary>
    public BaseItemEntity? Item { get; set; }
}
