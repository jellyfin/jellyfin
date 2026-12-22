using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 4: applies a <see cref="PersistencePlan"/> to the database.
/// </summary>
/// <remarks>
/// What a scan finds only gets into the database through the executor. It applies one plan in one
/// transaction with batched statements (no query per item) and either commits all of it or none of it.
/// After a commit it raises the library change events and enqueues the plan's follow-up jobs.
/// All scans together write one plan after the other. The refresh of a single item does not wait for them, so the executor
/// has to be thread safe.
/// </remarks>
public interface IPersistenceExecutor
{
    /// <summary>
    /// Applies a plan.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The outcome. A rollback is reported through <see cref="PersistenceResult.Committed"/>, not by throwing.</returns>
    ValueTask<PersistenceResult> ExecuteAsync(PersistencePlan plan, CancellationToken cancellationToken);
}
