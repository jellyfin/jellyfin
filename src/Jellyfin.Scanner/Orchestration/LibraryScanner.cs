using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Scanner.Configuration;
using Jellyfin.Scanner.Orchestration.Queue;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration;

/// <summary>
/// The entry point for everybody who wants something scanned. The queue decides when, the pipeline does it.
/// </summary>
internal sealed class LibraryScanner : ILibraryScanner, IDisposable
{
    private readonly SemaphoreSlim _stateGate = new(1, 1);
    private readonly ScanQueue _queue;
    private readonly Lazy<ILibraryMonitor> _monitor;
    private readonly IServerConfigurationManager _configurationManager;
    private readonly IJellyfinDatabaseProvider _databaseProvider;
    private bool _isMonitorStopped;
    private bool _isBulkWriting;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryScanner"/> class.
    /// </summary>
    /// <param name="queue">The queue.</param>
    /// <param name="monitor">The library monitor. It needs this class itself.</param>
    /// <param name="configurationManager">The configuration manager.</param>
    /// <param name="databaseProvider">The database provider, told while scans run.</param>
    public LibraryScanner(ScanQueue queue, Lazy<ILibraryMonitor> monitor, IServerConfigurationManager configurationManager, IJellyfinDatabaseProvider databaseProvider)
    {
        _queue = queue;
        _monitor = monitor;
        _configurationManager = configurationManager;
        _databaseProvider = databaseProvider;

        _queue.Starting += (_, _) => UpdateScanState();
        _queue.ProgressChanged += (_, e) => ProgressChanged?.Invoke(this, e);
        _queue.Completed += (_, e) =>
        {
            UpdateScanState();
            ScanCompleted?.Invoke(this, e);
        };
    }

    /// <inheritdoc />
    public event EventHandler<ScanProgressEventArgs>? ProgressChanged;

    /// <inheritdoc />
    public event EventHandler<ScanCompletedEventArgs>? ScanCompleted;

    /// <inheritdoc />
    public bool IsScanRunning => _queue.IsRunning;

    /// <inheritdoc />
    public IReadOnlyList<ActiveScan> GetScans() => _queue.GetScans();

    /// <inheritdoc />
    public Task<ScanResult> QueueScan(ScanRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return _queue.AddAsync(request);
    }

    /// <inheritdoc />
    public Task<ScanResult> RunAsync(ScanRequest request, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return _queue.RunAsync(request, progress, cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose() => _stateGate.Dispose();

    // Called when a scan starts and when one ends. Overlapping scans count as one run, which ends with the last of them.
    private void UpdateScanState()
    {
        _stateGate.Wait();
        try
        {
            var isRunning = _queue.IsRunning;
            UpdateMonitor(isRunning);
            UpdateDatabase(isRunning);
        }
        finally
        {
            _stateGate.Release();
        }
    }

    // Usually the monitor runs all the time. Some network shares cannot take both at once.
    private void UpdateMonitor(bool isRunning)
    {
        var isStopped = isRunning && (_isMonitorStopped || !_configurationManager.GetScannerOptions().KeepLibraryMonitorRunning);
        if (isStopped == _isMonitorStopped)
        {
            return;
        }

        _isMonitorStopped = isStopped;
        if (isStopped)
        {
            _monitor.Value.Stop();
        }
        else
        {
            _monitor.Value.Start();
        }
    }

    // A scan commits many large transactions one after the other, and the database can set itself up for them, such as by
    // checkpointing less often.
    private void UpdateDatabase(bool isRunning)
    {
        if (isRunning == _isBulkWriting)
        {
            return;
        }

        _isBulkWriting = isRunning;
        if (isRunning)
        {
            _databaseProvider.BeginBulkWrites();
        }
        else
        {
            // The scan has ended, so its result does not wait for the database to tidy up.
            _ = _databaseProvider.EndBulkWritesAsync();
        }
    }
}
