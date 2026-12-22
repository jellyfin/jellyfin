using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Scanner.Interception;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.PostProcessing.Queue;

/// <summary>
/// Runs a job and stores what came of it.
/// </summary>
internal sealed class JobRunner
{
    private readonly InterceptorChain<IPostProcessingInterceptor> _interceptors;
    private readonly JobStore _store;
    private readonly JobProgress _progress;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<JobRunner> _logger;
    private readonly Dictionary<string, IPostProcessingJobHandler> _handlers = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="JobRunner"/> class.
    /// </summary>
    /// <param name="handlers">The handlers.</param>
    /// <param name="interceptors">The interceptors.</param>
    /// <param name="store">Stores the jobs.</param>
    /// <param name="progress">The progress of the queue.</param>
    /// <param name="timeProvider">The clock.</param>
    /// <param name="logger">The logger.</param>
    public JobRunner(
        IEnumerable<IPostProcessingJobHandler> handlers,
        InterceptorChain<IPostProcessingInterceptor> interceptors,
        JobStore store,
        JobProgress progress,
        TimeProvider timeProvider,
        ILogger<JobRunner> logger)
    {
        _interceptors = interceptors;
        _store = store;
        _progress = progress;
        _timeProvider = timeProvider;
        _logger = logger;

        foreach (var handler in handlers)
        {
            // The server's own come first, so a plugin can replace them.
            if (_handlers.TryGetValue(handler.JobType, out var replaced))
            {
                _logger.LogInformation("{Handler} replaces {Replaced} for {JobType} jobs", handler.GetType().Name, replaced.GetType().Name, handler.JobType);
            }

            _handlers[handler.JobType] = handler;
        }
    }

    /// <summary>
    /// Gets the job types that can be handled.
    /// </summary>
    public IReadOnlyCollection<string> JobTypes => _handlers.Keys;

    /// <summary>
    /// Runs a job.
    /// </summary>
    /// <param name="job">The job.</param>
    /// <param name="stopAt">When the job has to stop, or <c>null</c> if it does not. If that has passed, the job waits.</param>
    /// <param name="cancellationToken">Stops the job because the server shuts down.</param>
    /// <returns>A task.</returns>
    public async Task RunAsync(PostProcessingJobEntity job, DateTimeOffset? stopAt, CancellationToken cancellationToken)
    {
        // Its time ended before it could start. Handlers can do much before they look at the token, so it does not start at all.
        if (stopAt <= _timeProvider.GetUtcNow())
        {
            _logger.LogDebug("{JobType} for {ItemId} waits for the next time it may run", job.JobType, job.ItemId);
            await _store.ReleaseAsync(job.Id).ConfigureAwait(false);
            return;
        }

        using var timer = stopAt is null ? new CancellationTokenSource() : new CancellationTokenSource(GetTimeLeft(stopAt.Value), _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, cancellationToken);

        var description = new PostProcessingJob
        {
            Id = job.Id,
            ItemId = job.ItemId,
            JobType = job.JobType,
            Priority = job.Priority,
            Attempts = job.Attempts,
            State = job.State,
            IgnoresSchedule = job.IgnoresSchedule,
            ReplaceExisting = job.ReplaceExisting,
            CorrelationId = job.CorrelationId
        };
        var outcome = await HandleAsync(description, linked.Token).ConfigureAwait(false);
        if (outcome is null)
        {
            _logger.LogDebug("{JobType} for {ItemId} was stopped and continues later", job.JobType, job.ItemId);
            await _store.ReleaseAsync(job.Id).ConfigureAwait(false);
            return;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        switch (outcome)
        {
            case PostProcessingJobOutcome.Completed or PostProcessingJobOutcome.Skipped:
                await _store.CompleteAsync(job.Id).ConfigureAwait(false);
                break;
            case PostProcessingJobOutcome.Retry when job.Attempts < JobBackoff.MaxAttempts:
                var delay = JobBackoff.GetDelay(job.Attempts);
                _logger.LogInformation("{JobType} for {ItemId} failed and is tried again in {Delay}", job.JobType, job.ItemId, delay);
                await _store.RetryAsync(job.Id, now + delay).ConfigureAwait(false);
                break;
            default:
                _logger.LogWarning("{JobType} for {ItemId} failed {Attempts} time(s) and is given up", job.JobType, job.ItemId, job.Attempts);
                await _store.AbandonAsync(job.Id, now + JobBackoff.AbandonedFor).ConfigureAwait(false);
                break;
        }

        await _interceptors.NotifyAsync(i => i.AfterRunAsync(description, outcome.Value, cancellationToken)).ConfigureAwait(false);
        _progress.AddFinished(outcome is PostProcessingJobOutcome.Retry or PostProcessingJobOutcome.Failed);
    }

    private TimeSpan GetTimeLeft(DateTimeOffset stopAt)
    {
        var left = stopAt - _timeProvider.GetUtcNow();
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    private async Task<PostProcessingJobOutcome?> HandleAsync(PostProcessingJob job, CancellationToken cancellationToken)
    {
        try
        {
            if (await _interceptors.ChangeAsync(job, async (i, j) => await i.ShouldRunAsync(j, cancellationToken).ConfigureAwait(false) ? j : null, cancellationToken).ConfigureAwait(false) is null)
            {
                return PostProcessingJobOutcome.Skipped;
            }

            var outcome = await _handlers[job.JobType].HandleAsync(job, cancellationToken).ConfigureAwait(false);

            // Much of what handlers call reports being stopped as a failure.
            return cancellationToken.IsCancellationRequested && outcome is PostProcessingJobOutcome.Retry or PostProcessingJobOutcome.Failed ? null : outcome;
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "{JobType} for {ItemId} was stopped", job.JobType, job.ItemId);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in {JobType} for {ItemId}", job.JobType, job.ItemId);
            return PostProcessingJobOutcome.Retry;
        }
    }
}
