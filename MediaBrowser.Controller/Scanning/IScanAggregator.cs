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
/// Aggregators see each subtree's plan before it
/// is applied and may add operations to it, so derived items are written in the same transaction as the
/// items they come from. At the end of the scan they may add a final set of operations (for example
/// deleting by-name items nothing refers to any more).
/// <para>
/// Aggregators may read from the database, but return what they want written instead of writing it. They are
/// called from the single Stage 4 writer in <see cref="IHasOrder.Order"/> order and must not start their
/// own parallel work.
/// </para>
/// <para>
/// The end of the scan is also the place for work that needs the whole library, such as drawing an image of it. Everything
/// is committed by then, so an aggregator may also refresh single items through <see cref="IProviderManager.RefreshSingleItem"/>,
/// or use a service that stores something itself, such as the collection manager. No scan writes anything else in the meantime.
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
    /// Runs once after every subtree of the scan has been committed. If one aggregator fails, the others still run.
    /// </summary>
    /// <remarks>
    /// This includes scans of single paths, which come with every change that the library monitor finds. Something that only
    /// has to run after a scan of whole libraries should check the mode of <see cref="ScanResult.Request"/>.
    /// </remarks>
    /// <param name="result">The scan totals so far.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A final plan to apply, or <c>null</c> if there is nothing to write.</returns>
    ValueTask<PersistencePlan?> CompleteScanAsync(ScanResult result, CancellationToken cancellationToken);
}
