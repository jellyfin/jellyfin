using System;
using System.ComponentModel;

namespace MediaBrowser.Model.Entities;

/// <summary>
/// What the scan that refreshes a library has done so far. The numbers are those of the whole scan, which can include other
/// libraries.
/// </summary>
public class LibraryRefreshDetailsDto
{
    /// <summary>
    /// Gets or sets the ID of the scan.
    /// </summary>
    public Guid ScanId { get; set; }

    /// <summary>
    /// Gets or sets the furthest stage that has started.
    /// </summary>
    [DefaultValue(LibraryRefreshStage.Unknown)]
    public LibraryRefreshStage Stage { get; set; }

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
