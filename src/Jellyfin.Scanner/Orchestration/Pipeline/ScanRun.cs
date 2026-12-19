using System;
using Jellyfin.Scanner.Orchestration.Progress;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// What all steps of one scan share.
/// </summary>
internal sealed class ScanRun
{
    /// <summary>
    /// Gets the request.
    /// </summary>
    public required ScanRequest Request { get; init; }

    /// <summary>
    /// Gets the cache of containers and identified items.
    /// </summary>
    public required FileScanScope Scope { get; init; }

    /// <summary>
    /// Gets the directory listing cache.
    /// </summary>
    public required IDirectoryService DirectoryService { get; init; }

    /// <summary>
    /// Gets the progress.
    /// </summary>
    public required ScanProgressTracker Progress { get; init; }

    /// <summary>
    /// Gets or sets the totals so far.
    /// </summary>
    public required ScanResult Totals { get; set; }

    /// <summary>
    /// Creates the context for a root.
    /// </summary>
    /// <param name="root">The root.</param>
    /// <returns>The context.</returns>
    public ScanContext CreateContext(LibraryScanRoot root) => new(Request, root, Scope, DirectoryService);
}
