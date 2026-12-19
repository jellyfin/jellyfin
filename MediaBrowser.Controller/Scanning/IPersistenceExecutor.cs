using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 4: applies a <see cref="PersistencePlan"/> to the database.
/// </summary>
/// <remarks>
/// The executor is the only scanner component that writes to the database. It applies one plan in one
/// transaction with batched statements (no query per item) and either commits all of it or none of it.
/// After a commit it raises the library change events and enqueues the plan's follow-up jobs.
/// The orchestrator calls it from a single writer; it does not need to be thread safe.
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
