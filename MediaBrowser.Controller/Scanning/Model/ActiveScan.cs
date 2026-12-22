using System;
using System.Collections.Generic;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// A snapshot of a scan that is running or waiting.
/// </summary>
public sealed record ActiveScan
{
    /// <summary>
    /// Gets the request. If several requests were merged, this is the one that covers all of them.
    /// </summary>
    public required ScanRequest Request { get; init; }

    /// <summary>
    /// Gets the libraries that the scan reads or changes. Empty if it is only about items that are in no library.
    /// </summary>
    public required IReadOnlyCollection<Guid> LibraryIds { get; init; }

    /// <summary>
    /// Gets the items that the scan refreshes, together with everything in them: those of the request, and those that a refresh
    /// of them includes outside them, such as the albums of an artist without a folder. Empty for scans of libraries and paths.
    /// </summary>
    public required IReadOnlyCollection<Guid> ItemIds { get; init; }

    /// <summary>
    /// Gets the time at which the scan started, or <c>null</c> if it is still waiting.
    /// </summary>
    public DateTime? StartedUtc { get; init; }

    /// <summary>
    /// Gets a value indicating whether the scan was cancelled, but has not ended yet.
    /// </summary>
    public bool IsStopping { get; init; }

    /// <summary>
    /// Gets the latest progress, or <c>null</c> if there is none yet.
    /// </summary>
    public ScanProgress? Progress { get; init; }
}
