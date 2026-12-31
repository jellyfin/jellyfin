using System;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// The summary of a finished scan.
/// </summary>
public sealed record ScanResult
{
    /// <summary>
    /// Gets the request that was processed.
    /// </summary>
    public required ScanRequest Request { get; init; }

    /// <summary>
    /// Gets how the scan ended.
    /// </summary>
    public ScanStatus Status { get; init; }

    /// <summary>
    /// Gets the number of candidate files the scan saw.
    /// </summary>
    public int FilesScanned { get; init; }

    /// <summary>
    /// Gets the number of inserted items.
    /// </summary>
    public int ItemsAdded { get; init; }

    /// <summary>
    /// Gets the number of updated items.
    /// </summary>
    public int ItemsUpdated { get; init; }

    /// <summary>
    /// Gets the number of moved items.
    /// </summary>
    public int ItemsMoved { get; init; }

    /// <summary>
    /// Gets the number of deleted items.
    /// </summary>
    public int ItemsRemoved { get; init; }

    /// <summary>
    /// Gets a value indicating whether any image changed during the scan.
    /// </summary>
    public bool ImagesChanged { get; init; }

    /// <summary>
    /// Gets the start time, in UTC.
    /// </summary>
    public DateTime StartedUtc { get; init; }

    /// <summary>
    /// Gets the duration.
    /// </summary>
    public TimeSpan Duration { get; init; }

    /// <summary>
    /// Gets the error that stopped the scan, if any.
    /// </summary>
    public Exception? Error { get; init; }
}
