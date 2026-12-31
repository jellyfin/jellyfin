using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// The per-root state of a running scan, handed to every stage component.
/// </summary>
/// <remarks>
/// The orchestrator creates one context per <see cref="LibraryScanRoot"/>. All contexts of one scan share
/// the same <see cref="FileScanScope"/>. Components may read from the context and use the scope's cache;
/// they must not keep a reference to it after the call returns.
/// </remarks>
public sealed class ScanContext
{
    private readonly ConcurrentDictionary<string, bool> _incompletePaths = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="ScanContext"/> class.
    /// </summary>
    /// <param name="request">The request being processed.</param>
    /// <param name="root">The library root being scanned.</param>
    /// <param name="scope">The scan-scoped cache.</param>
    /// <param name="directoryService">The directory listing cache for this scan.</param>
    public ScanContext(ScanRequest request, LibraryScanRoot root, FileScanScope scope, IDirectoryService directoryService)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(directoryService);

        Request = request;
        Root = root;
        Scope = scope;
        DirectoryService = directoryService;
    }

    /// <summary>
    /// Gets the request being processed.
    /// </summary>
    public ScanRequest Request { get; }

    /// <summary>
    /// Gets the library root being scanned.
    /// </summary>
    public LibraryScanRoot Root { get; }

    /// <summary>
    /// Gets the scan-scoped cache of containers and identified items.
    /// </summary>
    public FileScanScope Scope { get; }

    /// <summary>
    /// Gets the directory listing cache for this scan.
    /// </summary>
    public IDirectoryService DirectoryService { get; }

    /// <summary>
    /// Gets the library options of <see cref="Root"/>.
    /// </summary>
    public LibraryOptions LibraryOptions => Root.LibraryOptions;

    /// <summary>
    /// Gets the content type of the library, if one is configured. A hint, not a rule.
    /// </summary>
    public CollectionType? CollectionType => Root.CollectionType;

    /// <summary>
    /// Gets the correlation ID of the scan.
    /// </summary>
    public Guid CorrelationId => Request.CorrelationId;

    /// <summary>
    /// Gets the folders that could not be read completely, as reported through <see cref="MarkIncomplete"/>.
    /// </summary>
    public IReadOnlyCollection<string> IncompletePaths => _incompletePaths.Keys.ToArray();

    /// <summary>
    /// Records that a folder could not be read completely.
    /// </summary>
    /// <remarks>
    /// File scan providers call this instead of failing the whole scan. Known files below the folder are then
    /// not reported as <see cref="FileChangeKind.Removed"/> just because they were not seen.
    /// </remarks>
    /// <param name="path">The folder.</param>
    public void MarkIncomplete(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        _incompletePaths.TryAdd(path, true);
    }
}
