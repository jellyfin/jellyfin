using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.PostProcessing.Queue;

/// <summary>
/// Stage 5: accepts jobs and stores them for the <see cref="PostProcessingWorker"/>.
/// </summary>
internal sealed class PostProcessingQueue : IPostProcessingQueue
{
    private readonly JobStore _store;
    private readonly JobSchedule _schedule;
    private readonly JobSignal _signal;
    private readonly JobProgress _progress;

    /// <summary>
    /// Initializes a new instance of the <see cref="PostProcessingQueue"/> class.
    /// </summary>
    /// <param name="store">Stores the jobs.</param>
    /// <param name="schedule">Knows when jobs may run.</param>
    /// <param name="signal">Wakes the worker.</param>
    /// <param name="progress">The progress of the queue.</param>
    public PostProcessingQueue(JobStore store, JobSchedule schedule, JobSignal signal, JobProgress progress)
    {
        _store = store;
        _schedule = schedule;
        _signal = signal;
        _progress = progress;
    }

    /// <inheritdoc />
    public event EventHandler<PostProcessingProgressEventArgs>? ProgressChanged
    {
        add => _progress.Changed += value;
        remove => _progress.Changed -= value;
    }

    /// <inheritdoc />
    public PostProcessingProgress Progress => _progress.Current;

    /// <inheritdoc />
    public async ValueTask<int> EnqueueAsync(IReadOnlyCollection<PostProcessingJob> jobs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobs);

        var timings = new Dictionary<string, JobTiming>(StringComparer.Ordinal);
        var accepted = new List<PostProcessingJob>(jobs.Count);
        foreach (var job in jobs)
        {
            if (!timings.TryGetValue(job.JobType, out var timing))
            {
                timings[job.JobType] = timing = _schedule.GetTiming(job.JobType);
            }

            if (!timing.IsAutomatic && !job.IgnoresSchedule && !job.ReplaceExisting)
            {
                // It would never run. If somebody starts the task of the type later, the task finds the item again. It would not know
                // that something is to be replaced, though, so such a job waits for it.
                continue;
            }

            // A task that starts in its own time has to stop when that is over. What a library wants with the scan does not.
            var isLimited = timing.ClosesAt is not null && job.CorrelationId is null;
            accepted.Add(isLimited ? job with { IgnoresSchedule = false } : job);
        }

        if (accepted.Count == 0)
        {
            return 0;
        }

        var waiting = await _store.AddAsync(accepted, cancellationToken).ConfigureAwait(false);
        _signal.Set();
        return waiting;
    }

    /// <inheritdoc />
    public async ValueTask<int> GetPendingCountAsync(string? jobType, CancellationToken cancellationToken)
        => await _store.CountUnfinishedAsync(jobType, cancellationToken).ConfigureAwait(false);
}
