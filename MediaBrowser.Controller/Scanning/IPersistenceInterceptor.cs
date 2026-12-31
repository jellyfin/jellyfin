using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 4: sees every plan right before it is written, and what came of it.
/// </summary>
/// <remarks>
/// A plan holds all changes to a part of the library, which are written in one transaction, and the post-processing jobs that
/// follow. The plan of a refresh of a single item and the plans at the end of a scan are included. To derive more items from a
/// plan, or to do something once at the end of a scan, use an <see cref="IScanAggregator"/>.
/// </remarks>
public interface IPersistenceInterceptor : IScanInterceptor
{
    /// <summary>
    /// Sees a plan before it is written. Plans without any operations are left out.
    /// </summary>
    /// <param name="plan">The plan, with everything the aggregators have added.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>
    /// The plan to write. Operations and jobs can be added, changed and left out. An operation that others depend on, such as
    /// the one that adds their parent, has to stay, or nothing of the plan is written.
    /// </returns>
    ValueTask<PersistencePlan> BeforeWriteAsync(PersistencePlan plan, CancellationToken cancellationToken) => ValueTask.FromResult(plan);

    /// <summary>
    /// Called after a plan was committed. The items can be read from the library by then.
    /// </summary>
    /// <param name="result">What was written. <see cref="PersistenceResult.Plan"/> is the plan.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task. The next plan waits for it.</returns>
    ValueTask AfterCommitAsync(PersistenceResult result, CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
