using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Helpers for <see cref="IPostProcessingQueue"/>.
/// </summary>
public static class PostProcessingQueueExtensions
{
    private const int BatchSize = 500;

    /// <summary>
    /// Enqueues a job for each of many existing items. This is what the scheduled tasks for the job types do.
    /// </summary>
    /// <remarks>
    /// The jobs come after those of new and changed files, and they run even if it is not the time for their type,
    /// because somebody or a trigger started the task.
    /// </remarks>
    /// <param name="queue">The queue.</param>
    /// <param name="jobType">The job type.</param>
    /// <param name="itemIds">The IDs of the items.</param>
    /// <param name="progress">The progress of the enqueueing. It does not include the work of the jobs.</param>
    /// <param name="priority">The priority. Slow types should be below 0, so that the quick ones do not wait for all of them.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the jobs are stored.</returns>
    public static async Task BackfillAsync(
        this IPostProcessingQueue queue,
        string jobType,
        IReadOnlyCollection<Guid> itemIds,
        IProgress<double> progress,
        int priority,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(itemIds);
        ArgumentNullException.ThrowIfNull(progress);

        var count = 0;
        foreach (var batch in itemIds.Chunk(BatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();

            await queue.EnqueueAsync(
                batch.Select(id => new PostProcessingJob { ItemId = id, JobType = jobType, Priority = priority, IgnoresSchedule = true }).ToList(),
                cancellationToken).ConfigureAwait(false);

            count += batch.Length;
            progress.Report(100d * count / itemIds.Count);
        }

        progress.Report(100);
    }
}
