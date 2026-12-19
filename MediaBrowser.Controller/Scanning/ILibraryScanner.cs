using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// The scan orchestrator: the single entry point for library scans.
/// </summary>
/// <remarks>
/// The orchestrator connects the stages, decides how much each stage fans out, runs one scan per library
/// at a time and merges requests that overlap. It is the only component that decides on parallelism.
/// </remarks>
public interface ILibraryScanner
{
    /// <summary>
    /// Raised when the progress of a running scan changes.
    /// </summary>
    event EventHandler<ScanProgressEventArgs>? ProgressChanged;

    /// <summary>
    /// Raised when a scan has finished, whatever its <see cref="ScanStatus"/>.
    /// </summary>
    event EventHandler<ScanCompletedEventArgs>? ScanCompleted;

    /// <summary>
    /// Gets a value indicating whether a scan is running.
    /// </summary>
    bool IsScanRunning { get; }

    /// <summary>
    /// Gets the scans that are running, followed by those that are waiting, each with its latest progress.
    /// </summary>
    /// <returns>The scans. Empty if nothing is going on.</returns>
    IReadOnlyList<ActiveScan> GetScans();

    /// <summary>
    /// Queues a request behind the scans that are running or queued. Overlapping requests may be merged.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A task that completes with the result of the scan that covered the request.</returns>
    Task<ScanResult> QueueScan(ScanRequest request);

    /// <summary>
    /// Runs a request now and waits for it. Used by the scheduled library scan task.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="progress">Receives overall progress from 0 to 100.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The scan result.</returns>
    Task<ScanResult> RunAsync(ScanRequest request, IProgress<double>? progress, CancellationToken cancellationToken);
}
