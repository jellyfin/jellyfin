using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 4: derives data from what is being persisted, such as artists, genres, studios, people and automatic collections.
/// </summary>
/// <remarks>
/// Aggregators replace the post-scan sweeps of the legacy scanner. They see each subtree's plan before it
/// is applied and may add operations to it, so derived items are written in the same transaction as the
/// items they come from. At the end of the scan they may add a final set of operations (for example
/// deleting by-name items nothing refers to any more).
/// <para>
/// Aggregators may read from the database but never write; they return operations instead. They are
/// called from the single Stage 4 writer in <see cref="IHasOrder.Order"/> order and must not start their
/// own parallel work.
/// </para>
/// </remarks>
public interface IScanAggregator : IHasOrder
{
    /// <summary>
    /// Gets the name of the aggregator, used in logs.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Inspects a subtree's plan before it is applied.
    /// </summary>
    /// <param name="plan">The plan, including the operations added by earlier aggregators.</param>
    /// <param name="request">The scan request.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The operations to append to the plan. Empty if none.</returns>
    ValueTask<IReadOnlyList<PersistenceOperation>> AggregateSubtreeAsync(PersistencePlan plan, ScanRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Runs once after every subtree of the scan has been committed.
    /// </summary>
    /// <param name="result">The scan totals so far.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A final plan to apply, or <c>null</c> if there is nothing to write.</returns>
    ValueTask<PersistencePlan?> CompleteScanAsync(ScanResult result, CancellationToken cancellationToken);
}
