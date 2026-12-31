using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Scanner.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.PostProcessing.Queue;

/// <summary>
/// Starts the jobs of the queue when it is their time, as many at once as the options allow. Nothing new starts while the
/// library is scanned.
/// </summary>
internal sealed class PostProcessingWorker : BackgroundService
{
    // Windows that open and backoffs that end do not wake the worker, so it looks from time to time.
    private static readonly TimeSpan _pollInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan _startupPollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _progressInterval = TimeSpan.FromSeconds(1);

    private readonly JobStore _store;
    private readonly JobSchedule _schedule;
    private readonly JobRunner _runner;
    private readonly JobSignal _signal;
    private readonly JobProgress _progress;
    private readonly IServerApplicationHost _applicationHost;
    private readonly ILibraryScanner _scanner;
    private readonly IConfigurationManager _configurationManager;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PostProcessingWorker> _logger;
    private readonly ConcurrentDictionary<Guid, RunningJob> _running = new();
    private bool _hasCleanedUp;
    private long? _lastProgress;

    /// <summary>
    /// Initializes a new instance of the <see cref="PostProcessingWorker"/> class.
    /// </summary>
    /// <param name="store">Stores the jobs.</param>
    /// <param name="schedule">Knows when jobs may run.</param>
    /// <param name="runner">Runs the jobs.</param>
    /// <param name="signal">Wakes the worker.</param>
    /// <param name="progress">The progress of the queue.</param>
    /// <param name="applicationHost">Knows when the server has started.</param>
    /// <param name="scanner">Knows whether the scanner is running.</param>
    /// <param name="configurationManager">The configuration manager.</param>
    /// <param name="timeProvider">The clock.</param>
    /// <param name="logger">The logger.</param>
    public PostProcessingWorker(
        JobStore store,
        JobSchedule schedule,
        JobRunner runner,
        JobSignal signal,
        JobProgress progress,
        IServerApplicationHost applicationHost,
        ILibraryScanner scanner,
        IConfigurationManager configurationManager,
        TimeProvider timeProvider,
        ILogger<PostProcessingWorker> logger)
    {
        _store = store;
        _schedule = schedule;
        _runner = runner;
        _signal = signal;
        _progress = progress;
        _applicationHost = applicationHost;
        _scanner = scanner;
        _configurationManager = configurationManager;
        _timeProvider = timeProvider;
        _logger = logger;

        _scanner.ScanCompleted += (_, _) => _signal.Set();
    }

    /// <summary>
    /// Starts every job that can run now.
    /// </summary>
    /// <param name="cancellationToken">Stops the jobs.</param>
    /// <returns>A task that completes when the jobs have started.</returns>
    internal async Task StartReadyJobsAsync(CancellationToken cancellationToken)
    {
        if (!_hasCleanedUp)
        {
            await _store.DeleteUnknownTypesAsync(_runner.JobTypes, cancellationToken).ConfigureAwait(false);
            _hasCleanedUp = true;
        }

        if (_scanner.IsScanRunning)
        {
            return;
        }

        var options = _configurationManager.GetScannerOptions();
        var limit = options.GetMaxDegreeOfParallelism(ScanStage.PostProcessing);

        // Jobs with little to do end before the next one is claimed. Then this goes on until the queue is empty.
        while (!_scanner.IsScanRunning
            && _running.Count < limit
            && CreateFilter(type => _running.Values.Count(r => string.Equals(r.JobType, type, StringComparison.Ordinal)) < options.GetJobLimit(type)) is { IsEmpty: false } filter
            && await _store.ClaimAsync(filter, cancellationToken).ConfigureAwait(false) is { } job)
        {
            RunInBackground(job, filter, cancellationToken);
            await ReportProgressAsync(true, cancellationToken).ConfigureAwait(false);
        }

        await ReportProgressAsync(!_running.IsEmpty, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits for the jobs that are running.
    /// </summary>
    /// <returns>A task that completes when none of them is running anymore.</returns>
    internal Task WaitForRunningJobsAsync() => Task.WhenAll(_running.Values.Select(r => r.Task));

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Hosted services start before the scheduled tasks are known and ffmpeg is found.
            while (!_applicationHost.CoreStartupHasCompleted)
            {
                await Task.Delay(_startupPollInterval, _timeProvider, stoppingToken).ConfigureAwait(false);
            }

            while (true)
            {
                try
                {
                    await StartReadyJobsAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    _logger.LogError(ex, "Error starting post-processing jobs");
                }

                await _signal.WaitAsync(_pollInterval, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogDebug("Post-processing stops");
        }
        finally
        {
            await WaitForRunningJobsAsync().ConfigureAwait(false);
        }
    }

    private void RunInBackground(PostProcessingJobEntity job, JobFilter filter, CancellationToken cancellationToken)
    {
        var running = new RunningJob(job.JobType);
        _running[job.Id] = running;

        // The end of the time in which the job was claimed, also if it has passed during the claim. The runner then puts it back.
        DateTimeOffset? stopAt = !job.IgnoresSchedule && filter.Deadlines.TryGetValue(job.JobType, out var deadline) ? deadline : null;

        // Handlers may block for long.
        running.Task = Task.Run(() => RunAsync(job, stopAt, cancellationToken), CancellationToken.None);
    }

    private async Task RunAsync(PostProcessingJobEntity job, DateTimeOffset? stopAt, CancellationToken cancellationToken)
    {
        try
        {
            await _runner.RunAsync(job, stopAt, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // It could not be stored, so the job runs again.
            _logger.LogError(ex, "Error storing the result of {JobType} for {ItemId}", job.JobType, job.ItemId);
        }
        finally
        {
            _running.TryRemove(job.Id, out _);
            _signal.Set();
        }
    }

    private JobFilter CreateFilter(Func<string, bool> canStart)
    {
        var timings = _runner.JobTypes.Where(canStart).ToDictionary(t => t, _schedule.GetTiming, StringComparer.Ordinal);
        return new JobFilter
        {
            OpenTypes = timings.Where(t => t.Value.IsOpen).Select(t => t.Key).ToArray(),
            ClosedTypes = timings.Where(t => !t.Value.IsOpen).Select(t => t.Key).ToArray(),
            Deadlines = timings
                .Where(t => t.Value is { IsOpen: true, ClosesAt: not null })
                .ToDictionary(t => t.Key, t => t.Value.ClosesAt!.Value, StringComparer.Ordinal),
            RunningIds = _running.Keys.ToArray(),
            Now = _timeProvider.GetUtcNow().UtcDateTime
        };
    }

    private async Task ReportProgressAsync(bool isBusy, CancellationToken cancellationToken)
    {
        // Counting is not worth it for every one of many short jobs.
        if (isBusy && _lastProgress is { } last && _timeProvider.GetElapsedTime(last) < _progressInterval)
        {
            return;
        }

        var ready = await _store.CountReadyAsync(CreateFilter(_ => true), cancellationToken).ConfigureAwait(false);
        _lastProgress = _timeProvider.GetTimestamp();
        var wasBusy = _progress.Current.Running + _progress.Current.Ready > 0;
        var progress = _progress.Publish(ready, _running.Count);
        if (wasBusy && progress.Ready + progress.Running == 0)
        {
            _logger.LogInformation("Post-processing finished {Finished} job(s), {Failed} of them failed", progress.Finished, progress.Failed);
        }
    }
}
