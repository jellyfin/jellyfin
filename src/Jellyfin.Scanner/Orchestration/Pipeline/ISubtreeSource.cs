using System;
using System.Collections.Generic;
using System.Threading;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Finds what a scan has to enrich and store.
/// </summary>
internal interface ISubtreeSource
{
    /// <summary>
    /// Gets the libraries whose items a request can change. No other scan may change them at the same time.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The IDs. <see cref="Guid.Empty"/> stands for items that are in no library, such as people.</returns>
    IReadOnlySet<Guid> GetLibraryIds(ScanRequest request);

    /// <summary>
    /// Finds the items and divides them into subtrees. It only goes on when the next stage has room for more.
    /// </summary>
    /// <param name="run">The scan.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The subtrees.</returns>
    IAsyncEnumerable<Subtree> ReadAsync(ScanRun run, CancellationToken cancellationToken);
}
