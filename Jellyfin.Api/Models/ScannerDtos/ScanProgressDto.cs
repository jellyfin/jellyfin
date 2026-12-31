using System;
using System.Collections.Generic;
using System.ComponentModel;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Api.Models.ScannerDtos;

/// <summary>
/// The progress of one scan.
/// </summary>
public class ScanProgressDto
{
    /// <summary>
    /// Gets or sets the ID of the scan. It is also in the log entries of the scan.
    /// </summary>
    public required Guid Id { get; set; }

    /// <summary>
    /// Gets or sets whether the scan is waiting, running or stopping.
    /// </summary>
    [DefaultValue(ScanState.Unknown)]
    public required ScanState State { get; set; }

    /// <summary>
    /// Gets or sets what kind of scan it is.
    /// </summary>
    [DefaultValue(ScanMode.Unknown)]
    public required ScanMode Mode { get; set; }

    /// <summary>
    /// Gets or sets the libraries that the scan is about. Empty if it is only about items that are in no library, such as people.
    /// </summary>
    public required IReadOnlyCollection<Guid> LibraryIds { get; set; }

    /// <summary>
    /// Gets or sets the items that are refreshed, together with everything in them. Empty for scans of libraries and paths.
    /// </summary>
    public required IReadOnlyCollection<Guid> ItemIds { get; set; }

    /// <summary>
    /// Gets or sets the paths that are scanned. Empty for scans of libraries and items.
    /// </summary>
    public required IReadOnlyCollection<string> Paths { get; set; }

    /// <summary>
    /// Gets or sets the time at which the scan started, if it did.
    /// </summary>
    public DateTime? StartTime { get; set; }

    /// <summary>
    /// Gets or sets the furthest stage that has started. The stages run at the same time for different items.
    /// </summary>
    public ScanStage? Stage { get; set; }

    /// <summary>
    /// Gets or sets the overall progress, from 0 to 100.
    /// </summary>
    public double Progress { get; set; }

    /// <summary>
    /// Gets or sets the number of files found.
    /// </summary>
    public int DetectedCount { get; set; }

    /// <summary>
    /// Gets or sets the number of new or changed files that were identified.
    /// </summary>
    public int IdentifiedCount { get; set; }

    /// <summary>
    /// Gets or sets the number of items that got their metadata.
    /// </summary>
    public int EnrichedCount { get; set; }

    /// <summary>
    /// Gets or sets the number of items that were stored.
    /// </summary>
    public int PersistedCount { get; set; }

    /// <summary>
    /// Gets or sets the number of post-processing jobs that were queued.
    /// </summary>
    public int DispatchedCount { get; set; }
}
