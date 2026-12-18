using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 5: the persistent queue of <see cref="PostProcessingJob"/>s.
/// </summary>
/// <remarks>
/// The queue survives restarts. Enqueueing is cheap and never waits for jobs to run, so the scan can
/// finish without waiting for post-processing. Enqueueing a job whose item and type are already pending
/// does not create a duplicate.
/// </remarks>
public interface IPostProcessingQueue
{
    /// <summary>
    /// Adds jobs to the queue.
    /// </summary>
    /// <param name="jobs">The jobs.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the jobs are stored.</returns>
    ValueTask EnqueueAsync(IReadOnlyCollection<PostProcessingJob> jobs, CancellationToken cancellationToken);

    /// <summary>
    /// Counts the jobs that have not finished.
    /// </summary>
    /// <param name="jobType">The job type to count, or <c>null</c> for all types.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The number of pending, running and failed jobs.</returns>
    ValueTask<int> GetPendingCountAsync(string? jobType, CancellationToken cancellationToken);
}
