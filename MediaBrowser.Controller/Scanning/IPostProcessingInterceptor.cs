using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 5: sees each post-processing job before it starts, and what came of it.
/// </summary>
/// <remarks>
/// To do the work of a job, or to add a new type of job, use an <see cref="IPostProcessingJobHandler"/>.
/// </remarks>
public interface IPostProcessingInterceptor : IScanInterceptor
{
    /// <summary>
    /// Decides whether a job runs.
    /// </summary>
    /// <param name="job">The job.</param>
    /// <param name="cancellationToken">Cancelled when the job has to stop.</param>
    /// <returns><c>false</c> to skip the job. It is then removed from the queue.</returns>
    ValueTask<bool> ShouldRunAsync(PostProcessingJob job, CancellationToken cancellationToken) => ValueTask.FromResult(true);

    /// <summary>
    /// Called after each attempt at a job. Not called for a job that was stopped and continues later.
    /// </summary>
    /// <param name="job">The job.</param>
    /// <param name="outcome">The outcome.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    ValueTask AfterRunAsync(PostProcessingJob job, PostProcessingJobOutcome outcome, CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
