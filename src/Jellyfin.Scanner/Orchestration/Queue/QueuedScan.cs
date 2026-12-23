using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Queue;

/// <summary>
/// A scan that waits or runs, for one or more requests.
/// </summary>
internal sealed class QueuedScan
{
    private ScanProgress? _latestProgress;

    /// <summary>
    /// Gets the request that runs.
    /// </summary>
    public required ScanRequest Request { get; init; }

    /// <summary>
    /// Gets the IDs of the libraries it needs for itself.
    /// </summary>
    public required IReadOnlySet<Guid> LibraryIds { get; init; }

    /// <summary>
    /// Gets the items it refreshes, for a refresh of items.
    /// </summary>
    public required IReadOnlyCollection<Guid> ItemIds { get; init; }

    /// <summary>
    /// Gets those who wait for it.
    /// </summary>
    public required IReadOnlyList<ScanWaiter> Waiters { get; init; }

    /// <summary>
    /// Gets the place in the order in which the requests came in.
    /// </summary>
    public required long Sequence { get; init; }

    /// <summary>
    /// Gets a value indicating whether the one who asked for it is in charge of it: it comes before all others, is not changed
    /// by them and can be cancelled.
    /// </summary>
    public bool IsDirect { get; init; }

    /// <summary>
    /// Gets the receiver of the progress, if somebody wants it.
    /// </summary>
    public IProgress<double>? Progress { get; init; }

    /// <summary>
    /// Gets or sets the time at which it started. Only the queue uses it, under its lock.
    /// </summary>
    public DateTime? StartedUtc { get; set; }

    /// <summary>
    /// Gets or sets the latest progress, if there is any. The scan reports it while others read it.
    /// </summary>
    public ScanProgress? LatestProgress
    {
        get => Volatile.Read(ref _latestProgress);
        set => Volatile.Write(ref _latestProgress, value);
    }

    /// <summary>
    /// Gets the source that stops the scan. It has no timer and is not linked to another one, so there is nothing to dispose,
    /// and it can still be cancelled while the scan ends.
    /// </summary>
    public CancellationTokenSource Cancellation { get; } = new();

    /// <summary>
    /// Checks whether this scan and another one need the same library.
    /// </summary>
    /// <remarks>
    /// A refresh of stored items does not wait for a scan of files, which can take hours. Stage 4 writes them one after the other, and
    /// notices if one has changed what the other had loaded.
    /// </remarks>
    /// <param name="other">The other scan.</param>
    /// <returns><c>true</c> if only one of them can run at a time.</returns>
    public bool ConflictsWith(QueuedScan other)
        => RequestMerger.IsRefresh(Request) == RequestMerger.IsRefresh(other.Request)
            && (LibraryIds.Overlaps(other.LibraryIds)

                // A library that was added since is part of such a scan too.
                || (RequestMerger.IsForAllLibraries(Request) && other.LibraryIds.Any(id => !id.Equals(Guid.Empty)))
                || (RequestMerger.IsForAllLibraries(other.Request) && LibraryIds.Any(id => !id.Equals(Guid.Empty))));
}
