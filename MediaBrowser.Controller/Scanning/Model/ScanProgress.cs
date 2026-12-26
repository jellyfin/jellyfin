using System;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// A snapshot of the progress of one scan.
/// </summary>
public sealed record ScanProgress
{
    /// <summary>
    /// Gets the correlation ID of the scan.
    /// </summary>
    public required Guid CorrelationId { get; init; }

    /// <summary>
    /// Gets the furthest stage that has started.
    /// </summary>
    public ScanStage Stage { get; init; }

    /// <summary>
    /// Gets the number of candidate files found.
    /// </summary>
    public int FilesFound { get; init; }

    /// <summary>
    /// Gets the number of files identified.
    /// </summary>
    public int Identified { get; init; }

    /// <summary>
    /// Gets the number of items enriched.
    /// </summary>
    public int Enriched { get; init; }

    /// <summary>
    /// Gets the number of items persisted.
    /// </summary>
    public int Persisted { get; init; }

    /// <summary>
    /// Gets the number of post-processing jobs queued.
    /// </summary>
    public int QueuedForPostProcessing { get; init; }

    /// <summary>
    /// Gets the overall progress, from 0 to 100.
    /// </summary>
    public double Percent { get; init; }
}
