using System.Collections.Generic;
using System.Threading;
using Jellyfin.Scanner.Orchestration.Queue;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Finds what a scan has to enrich and store.
/// </summary>
internal interface ISubtreeSource
{
    /// <summary>
    /// Gets what a request can change. No other scan may change its libraries at the same time.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The libraries, and for a refresh of items, the items.</returns>
    ScanTargets GetTargets(ScanRequest request);

    /// <summary>
    /// Finds the items and divides them into subtrees. It only goes on when the next stage has room for more.
    /// </summary>
    /// <param name="run">The scan.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The subtrees.</returns>
    IAsyncEnumerable<Subtree> ReadAsync(ScanRun run, CancellationToken cancellationToken);
}
