using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 4: turns an enriched container subtree into a top-down <see cref="PersistencePlan"/>.
/// </summary>
/// <remarks>
/// The planner matches carriers against existing rows (by path, then provider IDs, then a size and name
/// fingerprint for moves) and emits only the inserts, updates, moves and deletes that are needed. It may
/// read from the database. It must not write; that is the job of <see cref="IPersistenceExecutor"/>.
/// When <see cref="PersistenceInput.IsLibraryRootReachable"/> is <c>false</c> it must not emit deletes.
/// </remarks>
public interface IPersistencePlanner
{
    /// <summary>
    /// Builds the plan for one subtree.
    /// </summary>
    /// <param name="input">The enriched subtree and the removed files of the delta.</param>
    /// <param name="request">The scan request.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The plan.</returns>
    ValueTask<PersistencePlan> CreatePlanAsync(PersistenceInput input, ScanRequest request, CancellationToken cancellationToken);
}
