using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Providers;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// A request to scan one or more libraries, paths or items.
/// </summary>
public sealed record ScanRequest
{
    /// <summary>
    /// Gets the libraries to scan. Empty means all libraries.
    /// </summary>
    public IReadOnlyList<Guid> LibraryIds { get; init; } = [];

    /// <summary>
    /// Gets the paths to scan. Only used by <see cref="ScanMode.ScanPaths"/>; each path must lie inside one of the libraries.
    /// </summary>
    public IReadOnlyList<string> RootPaths { get; init; } = [];

    /// <summary>
    /// Gets the items to refresh. Only used by <see cref="ScanMode.EnrichMetadata"/> and <see cref="ScanMode.EnrichImages"/>.
    /// </summary>
    public IReadOnlyList<Guid> ItemIds { get; init; } = [];

    /// <summary>
    /// Gets the scan mode.
    /// </summary>
    public ScanMode Mode { get; init; } = ScanMode.ScanChanged;

    /// <summary>
    /// Gets the refresh options.
    /// </summary>
    public ScanRefreshOptions RefreshOptions { get; init; } = ScanRefreshOptions.Default;

    /// <summary>
    /// Gets the priority used to order queued requests.
    /// </summary>
    public RefreshPriority Priority { get; init; } = RefreshPriority.Normal;

    /// <summary>
    /// Gets the correlation ID that ties log entries, progress reports and post-processing jobs to this request.
    /// </summary>
    public Guid CorrelationId { get; init; } = Guid.NewGuid();
}
