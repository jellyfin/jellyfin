using System;

namespace MediaBrowser.Model.Entities;

/// <summary>
/// What the scan that refreshes a library has done so far. The numbers are those of the whole scan, which can include other
/// libraries.
/// </summary>
public class LibraryRefreshDetails
{
    /// <summary>
    /// Gets or sets the ID of the scan.
    /// </summary>
    public Guid ScanId { get; set; }

    /// <summary>
    /// Gets or sets the furthest stage that has started: FileScan, Identification, Aggregation, Enrichment or Persistence.
    /// </summary>
    public string Stage { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the number of files found.
    /// </summary>
    public int FilesFound { get; set; }

    /// <summary>
    /// Gets or sets the number of new or changed files that were identified.
    /// </summary>
    public int Identified { get; set; }

    /// <summary>
    /// Gets or sets the number of items that got their metadata.
    /// </summary>
    public int Enriched { get; set; }

    /// <summary>
    /// Gets or sets the number of items that were stored.
    /// </summary>
    public int Persisted { get; set; }

    /// <summary>
    /// Gets or sets the number of post-processing jobs that were queued.
    /// </summary>
    public int QueuedForPostProcessing { get; set; }
}
