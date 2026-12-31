using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Jellyfin.Scanner.Orchestration.Progress;
using MediaBrowser.Controller.Entities;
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
    /// Gets the limit for the items that Stage 3 works on at once.
    /// </summary>
    public required EnrichmentLimit EnrichmentLimit { get; init; }

    /// <summary>
    /// Gets or sets the totals so far.
    /// </summary>
    public required ScanResult Totals { get; set; }

    /// <summary>
    /// Gets the IDs of the files and folders that were added so far. Only Stage 4 uses it, one subtree after the other.
    /// </summary>
    public List<Guid> AddedItems { get; } = [];

    /// <summary>
    /// Gets the playlists and box sets that are read once everything else is stored.
    /// </summary>
    public ConcurrentQueue<(BaseItem List, ScanContext Context)> UnreadLists { get; } = new();

    /// <summary>
    /// Gets the items that Stage 4 did not write, because somebody else has saved them since Stage 3 loaded them.
    /// </summary>
    public ConcurrentQueue<ScanItem> OutdatedItems { get; } = new();

    /// <summary>
    /// Gets or sets a value indicating whether everything that a playlist or box set can name is stored.
    /// </summary>
    public bool IsEverythingStored { get; set; }

    /// <summary>
    /// Creates the context for a root.
    /// </summary>
    /// <param name="root">The root.</param>
    /// <returns>The context.</returns>
    public ScanContext CreateContext(LibraryScanRoot root) => new(Request, root, Scope, DirectoryService);
}
