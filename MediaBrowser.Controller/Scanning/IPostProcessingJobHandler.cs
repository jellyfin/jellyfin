using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 5: does the expensive optional work for one item, outside the scan.
/// </summary>
/// <remarks>
/// Handlers do chapter images, trickplay, media segments, subtitle extraction, keyframes, lyrics and
/// audio normalization. They run on their own scheduler after the scan has finished and must be
/// idempotent: a handler that finds its work already done returns <see cref="PostProcessingJobOutcome.Skipped"/>.
/// A handler may write the data it produces through the usual managers. It must not start its own parallel
/// work; the queue decides how many jobs of each type run at once.
/// </remarks>
public interface IPostProcessingJobHandler
{
    /// <summary>
    /// Gets the job type this handler processes. See <see cref="PostProcessingJobTypes"/>.
    /// </summary>
    string JobType { get; }

    /// <summary>
    /// Handles one job.
    /// </summary>
    /// <param name="job">The job.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The outcome.</returns>
    ValueTask<PostProcessingJobOutcome> HandleAsync(PostProcessingJob job, CancellationToken cancellationToken);
}
