using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 5: the persistent queue of <see cref="PostProcessingJob"/>s.
/// </summary>
/// <remarks>
/// <para>
/// The queue survives restarts. Enqueueing is cheap and never waits for jobs to run, so the scan can
/// finish without waiting for post-processing. An item has at most one job of each type, so enqueueing a job
/// that is already waiting does not create a duplicate.
/// </para>
/// <para>
/// When a job runs depends on the triggers of the scheduled task of its type. A task that runs at a time of the day
/// with a time limit only lets jobs run in that time. One without a time limit lets the jobs wait until the task
/// runs. An interval lets jobs run at any time. Without any trigger nothing runs unless somebody starts the task, so
/// the jobs of scans are not even stored, except for those that replace something.
/// <see cref="PostProcessingJob.IgnoresSchedule"/> overrides all of this, except for jobs without a scan that are added while
/// their type has a time limit: that is the task itself, which has to keep to it.
/// </para>
/// </remarks>
public interface IPostProcessingQueue
{
    /// <summary>
    /// Raised when jobs have started or finished. Not raised for each of them if there are many.
    /// </summary>
    event EventHandler<PostProcessingProgressEventArgs>? ProgressChanged;

    /// <summary>
    /// Gets the progress.
    /// </summary>
    PostProcessingProgress Progress { get; }

    /// <summary>
    /// Adds jobs to the queue. Jobs for items that do not exist are left out, and so are those that would not run, see the remarks.
    /// </summary>
    /// <param name="jobs">The jobs.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the jobs are stored, with the number of jobs that wait because of them: those that
    /// were added, and those that were waiting already for the same item and type.</returns>
    ValueTask<int> EnqueueAsync(IReadOnlyCollection<PostProcessingJob> jobs, CancellationToken cancellationToken);

    /// <summary>
    /// Counts the jobs that have not finished.
    /// </summary>
    /// <param name="jobType">The job type to count, or <c>null</c> for all types.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The number of pending, running and failed jobs.</returns>
    ValueTask<int> GetPendingCountAsync(string? jobType, CancellationToken cancellationToken);
}
