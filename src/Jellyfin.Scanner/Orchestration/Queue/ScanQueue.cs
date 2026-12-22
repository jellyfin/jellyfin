using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Threading;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Orchestration.Queue;

/// <summary>
/// Decides when a request runs: one scan per library at a time, the most urgent one first, and one scan for requests that
/// overlap.
/// </summary>
/// <remarks>
/// A running scan never takes on new requests, because it can already be past the files they are about.
/// </remarks>
internal sealed class ScanQueue : IDisposable
{
    private readonly ReaderWriterLockSlim _lock = new();
    private readonly List<QueuedScan> _waiting = [];
    private readonly Dictionary<QueuedScan, Task> _running = [];
    private readonly IScanRunner _runner;
    private readonly ILogger<ScanQueue> _logger;
    private long _lastSequence;
    private bool _isStopped;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScanQueue"/> class.
    /// </summary>
    /// <param name="runner">Runs the scans.</param>
    /// <param name="logger">The logger.</param>
    public ScanQueue(IScanRunner runner, ILogger<ScanQueue> logger)
    {
        _runner = runner;
        _logger = logger;
    }

    /// <summary>
    /// Raised before a scan starts.
    /// </summary>
    public event EventHandler? Starting;

    /// <summary>
    /// Raised with the progress of each scan.
    /// </summary>
    public event EventHandler<ScanProgressEventArgs>? ProgressChanged;

    /// <summary>
    /// Raised after a scan has ended, when <see cref="IsRunning"/> no longer includes it.
    /// </summary>
    public event EventHandler<ScanCompletedEventArgs>? Completed;

    /// <summary>
    /// Gets a value indicating whether a scan is running.
    /// </summary>
    public bool IsRunning
    {
        get
        {
            using (_lock.Read())
            {
                return _running.Count > 0;
            }
        }
    }

    /// <summary>
    /// Gets the scans that are running, followed by those that are waiting, with the next one first.
    /// </summary>
    /// <returns>The scans.</returns>
    public IReadOnlyList<ActiveScan> GetScans()
    {
        using (_lock.Read())
        {
            return _running.Keys.OrderBy(s => s.StartedUtc)
                .Concat(GetWaitingInOrder())
                .Select(s => new ActiveScan
                {
                    Request = s.Request,
                    LibraryIds = s.LibraryIds.Where(id => !id.Equals(Guid.Empty)).ToList(),
                    ItemIds = s.ItemIds,
                    StartedUtc = s.StartedUtc,
                    IsStopping = s.Cancellation.IsCancellationRequested,
                    Progress = s.LatestProgress
                })
                .ToList();
        }
    }

    /// <summary>
    /// Queues a request.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The result of the scan that covered it.</returns>
    public Task<ScanResult> AddAsync(ScanRequest request)
    {
        var waiter = new ScanWaiter(request);
        Add(waiter);
        return waiter.Task;
    }

    /// <summary>
    /// Runs a request as soon as the scans that are running leave its libraries free.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="progress">Receives the progress from 0 to 100.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The result.</returns>
    public async Task<ScanResult> RunAsync(ScanRequest request, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var waiter = new ScanWaiter(request);
        Add(waiter, isDirect: true, progress);
        using var registration = cancellationToken.Register(() => Cancel(waiter));
        return await waiter.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// Stops all scans and takes no more requests.
    /// </summary>
    /// <returns>A task that completes when nothing runs any more.</returns>
    public async Task StopAsync()
    {
        List<QueuedScan> waiting;
        List<KeyValuePair<QueuedScan, Task>> running;
        using (_lock.Write())
        {
            _isStopped = true;
            waiting = [.. _waiting];
            _waiting.Clear();
            running = [.. _running];
        }

        foreach (var waiter in waiting.SelectMany(s => s.Waiters))
        {
            waiter.Complete(CreateCancelled(waiter.Request));
        }

        foreach (var (scan, _) in running)
        {
            await scan.Cancellation.CancelAsync().ConfigureAwait(false);
        }

        await Task.WhenAll(running.Select(r => r.Value)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose() => _lock.Dispose();

    private static ScanResult CreateCancelled(ScanRequest request)
        => new() { Request = request, Status = ScanStatus.Cancelled, StartedUtc = DateTime.UtcNow };

    private void Add(ScanWaiter waiter, bool isDirect = false, IProgress<double>? progress = null)
    {
        var request = waiter.Request;
        var targets = _runner.GetTargets(request);
        using (_lock.Write())
        {
            if (!_isStopped)
            {
                var scan = new QueuedScan
                {
                    Request = request,
                    LibraryIds = targets.LibraryIds,
                    ItemIds = targets.ItemIds,
                    Waiters = [waiter],
                    Sequence = ++_lastSequence,
                    IsDirect = isDirect,
                    Progress = progress
                };
                _waiting.Add(MergeWithWaiting(scan));
                StartReady();
                return;
            }
        }

        waiter.Complete(CreateCancelled(request));
    }

    private QueuedScan MergeWithWaiting(QueuedScan scan)
    {
        // A merged scan can cover more of the others than its parts do.
        for (var i = 0; i < _waiting.Count; i++)
        {
            if (RequestMerger.Merge(_waiting[i], scan) is { } merged)
            {
                _logger.LogDebug("Scan request {ScanId} is merged with {OtherScanId}", scan.Request.CorrelationId, _waiting[i].Request.CorrelationId);
                _waiting.RemoveAt(i);
                scan = merged;
                i = -1;
            }
        }

        return scan;
    }

    private IEnumerable<QueuedScan> GetWaitingInOrder()
        => _waiting.OrderBy(s => s.IsDirect ? 0 : 1).ThenBy(s => s.Request.Priority).ThenBy(s => s.Sequence);

    private void StartReady()
    {
        // One that has to wait keeps its libraries, so that less urgent ones do not get ahead of it all the time.
        var blocking = _running.Keys.ToList();
        foreach (var scan in GetWaitingInOrder().ToList())
        {
            if (!blocking.Exists(scan.ConflictsWith))
            {
                _waiting.Remove(scan);
                scan.StartedUtc = DateTime.UtcNow;
                _running[scan] = Task.Run(() => RunAsync(scan), CancellationToken.None);
            }

            blocking.Add(scan);
        }
    }

    private async Task RunAsync(QueuedScan scan)
    {
        Raise(() => Starting?.Invoke(this, EventArgs.Empty));
        ScanResult result;
        try
        {
            result = await _runner.RunAsync(scan.Request, p => Report(scan, p), scan.Cancellation.Token).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Those who wait get the error with the result.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Library scan {ScanId} failed", scan.Request.CorrelationId);
            result = CreateCancelled(scan.Request) with { Status = ScanStatus.Failed, Error = ex };
        }

        using (_lock.Write())
        {
            _running.Remove(scan);
            StartReady();
        }

        Raise(() => Completed?.Invoke(this, new ScanCompletedEventArgs(result)));
        Complete(scan, result);
    }

    private void Report(QueuedScan scan, ScanProgress progress)
    {
        scan.LatestProgress = progress;
        scan.Progress?.Report(progress.Percent);
        Raise(() => ProgressChanged?.Invoke(this, new ScanProgressEventArgs(progress)));
    }

    private void Cancel(ScanWaiter waiter)
    {
        QueuedScan? waiting;
        QueuedScan? running;
        using (_lock.Write())
        {
            waiting = _waiting.Find(s => s.Waiters.Contains(waiter));
            running = _running.Keys.FirstOrDefault(s => s.Waiters.Contains(waiter));
            if (waiting is not null)
            {
                _waiting.Remove(waiting);
                StartReady();
            }
        }

        if (waiting is not null)
        {
            Complete(waiting, CreateCancelled(waiting.Request));
        }

        running?.Cancellation.Cancel();
    }

    private void Complete(QueuedScan scan, ScanResult result)
    {
        foreach (var waiter in scan.Waiters)
        {
            // Only the one in charge has cancelled it. The others still want theirs.
            if (scan.IsDirect && result.Status == ScanStatus.Cancelled && !waiter.Request.CorrelationId.Equals(scan.Request.CorrelationId))
            {
                Add(waiter);
            }
            else
            {
                waiter.Complete(result);
            }
        }
    }

    private void Raise(Action raise)
    {
        try
        {
            raise();
        }
#pragma warning disable CA1031 // Somebody who listens must not stop the scan.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Error in a handler of a scan event");
        }
    }
}
