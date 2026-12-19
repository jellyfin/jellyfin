using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Queue;

/// <summary>
/// Runs the scans that the queue starts.
/// </summary>
internal interface IScanRunner
{
    /// <summary>
    /// Gets the IDs of the libraries that a request reads or changes.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The IDs. <see cref="Guid.Empty"/> stands for items that are in no library, such as people.</returns>
    IReadOnlySet<Guid> GetLibraryIds(ScanRequest request);

    /// <summary>
    /// Runs a scan.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="report">Receives the progress.</param>
    /// <param name="cancellationToken">Stops the scan. Subtrees that are written already stay.</param>
    /// <returns>The result, also if the scan was cancelled or failed.</returns>
    Task<ScanResult> RunAsync(ScanRequest request, Action<ScanProgress> report, CancellationToken cancellationToken);
}
