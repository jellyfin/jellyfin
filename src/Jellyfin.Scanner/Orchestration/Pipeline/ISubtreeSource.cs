using System.Collections.Generic;
using System.Threading;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Finds what a scan has to enrich and store.
/// </summary>
internal interface ISubtreeSource
{
    /// <summary>
    /// Finds the items and divides them into subtrees. It only goes on when the next stage has room for more.
    /// </summary>
    /// <param name="run">The scan.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The subtrees.</returns>
    IAsyncEnumerable<Subtree> ReadAsync(ScanRun run, CancellationToken cancellationToken);
}
