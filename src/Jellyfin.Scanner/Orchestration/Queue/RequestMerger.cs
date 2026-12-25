using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Queue;

/// <summary>
/// Finds out whether one scan can do the work of two.
/// </summary>
internal static class RequestMerger
{
    /// <summary>
    /// Checks whether a request is about every library.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns><c>true</c> if it walks all libraries.</returns>
    public static bool IsForAllLibraries(ScanRequest request) => IsWalk(request) && request.LibraryIds.Count == 0;

    /// <summary>
    /// Checks whether a request is a refresh of stored items, which does not look at the files of a library.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns><c>true</c> if it is.</returns>
    public static bool IsRefresh(ScanRequest request) => request.Mode is ScanMode.EnrichMetadata or ScanMode.EnrichImages;

    /// <summary>
    /// Merges two scans that have not started.
    /// </summary>
    /// <param name="a">One scan.</param>
    /// <param name="b">The other scan.</param>
    /// <returns>The scan that replaces both, or <c>null</c> if they have to run one after the other.</returns>
    public static QueuedScan? Merge(QueuedScan a, QueuedScan b)
    {
        // Nobody else decides on a scan that somebody is in charge of, but it can do the work of others.
        if (!b.IsDirect && Covers(a, b))
        {
            return Create(a, b, a.Request);
        }

        if (!a.IsDirect && Covers(b, a))
        {
            return Create(b, a, b.Request);
        }

        if (a.IsDirect || b.IsDirect || a.Request.Mode != b.Request.Mode || a.Request.RefreshOptions != b.Request.RefreshOptions)
        {
            return null;
        }

        var (first, second) = a.Sequence < b.Sequence ? (a, b) : (b, a);
        return a.Request.Mode switch
        {
            ScanMode.ScanPaths when a.LibraryIds.Overlaps(b.LibraryIds) => Create(first, second, first.Request with
            {
                LibraryIds = a.Request.LibraryIds.Count == 0 || b.Request.LibraryIds.Count == 0 ? [] : first.Request.LibraryIds.Union(second.Request.LibraryIds).ToList(),
                RootPaths = first.Request.RootPaths.Union(second.Request.RootPaths, StringComparer.Ordinal).ToList()
            }),

            // One item that somebody waits for must not get stuck behind many others.
            ScanMode.EnrichMetadata or ScanMode.EnrichImages when a.Request.Priority == b.Request.Priority => Create(first, second, first.Request with
            {
                ItemIds = first.Request.ItemIds.Union(second.Request.ItemIds).ToList()
            }),
            _ => null
        };
    }

    private static bool IsWalk(ScanRequest request) => request.Mode is ScanMode.ScanAll or ScanMode.ScanChanged;

    private static bool Covers(QueuedScan large, QueuedScan small)
        => IsWalk(large.Request)
            && (small.Request.Mode is ScanMode.ScanPaths or ScanMode.ScanChanged || (small.Request.Mode == ScanMode.ScanAll && large.Request.Mode == ScanMode.ScanAll))
            && (IsForAllLibraries(large.Request) || (!IsForAllLibraries(small.Request) && GetRequestedIds(small).All(large.Request.LibraryIds.Contains)))
            && (large.Request.RefreshOptions == small.Request.RefreshOptions
                || (small.Request.RefreshOptions == ScanRefreshOptions.Default && IncludesDefault(large.Request.RefreshOptions)));

    // A scan also needs the libraries that have the folders of these, but does not scan all of them.
    private static IEnumerable<Guid> GetRequestedIds(QueuedScan scan) => scan.Request.LibraryIds.Count > 0 ? scan.Request.LibraryIds : scan.LibraryIds;

    private static bool IncludesDefault(ScanRefreshOptions options)
        => options is { EnableRemoteProviders: true, MetadataRefreshMode: >= MetadataRefreshMode.Default, ImageRefreshMode: >= MetadataRefreshMode.Default };

    private static QueuedScan Create(QueuedScan main, QueuedScan other, ScanRequest request)
        => new()
        {
            // Nobody waits longer than without the other one.
            Request = request with { Priority = (RefreshPriority)Math.Min((int)main.Request.Priority, (int)other.Request.Priority) },
            Sequence = Math.Min(main.Sequence, other.Sequence),
            LibraryIds = new HashSet<Guid>(main.LibraryIds.Concat(other.LibraryIds)),
            ItemIds = new HashSet<Guid>(main.ItemIds.Concat(other.ItemIds)),
            Waiters = [.. main.Waiters, .. other.Waiters],
            IsDirect = main.IsDirect,
            Progress = main.Progress
        };
}
