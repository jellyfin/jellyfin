using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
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
    private readonly SemaphoreSlim _monitorGate = new(1, 1);
    private readonly ScanQueue _queue;
    private readonly Lazy<ILibraryMonitor> _monitor;
    private readonly IServerConfigurationManager _configurationManager;
    private bool _isMonitorStopped;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryScanner"/> class.
    /// </summary>
    /// <param name="queue">The queue.</param>
    /// <param name="monitor">The library monitor. It needs this class itself.</param>
    /// <param name="configurationManager">The configuration manager.</param>
    public LibraryScanner(ScanQueue queue, Lazy<ILibraryMonitor> monitor, IServerConfigurationManager configurationManager)
    {
        _queue = queue;
        _monitor = monitor;
        _configurationManager = configurationManager;

        _queue.Starting += (_, _) => UpdateMonitor();
        _queue.ProgressChanged += (_, e) => ProgressChanged?.Invoke(this, e);
        _queue.Completed += (_, e) =>
        {
            UpdateMonitor();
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
    public void Dispose() => _monitorGate.Dispose();

    // Usually the monitor runs all the time. Some network shares cannot take both at once.
    private void UpdateMonitor()
    {
        _monitorGate.Wait();
        try
        {
            var isStopped = _queue.IsRunning && (_isMonitorStopped || !_configurationManager.GetScannerOptions().KeepLibraryMonitorRunning);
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
        finally
        {
            _monitorGate.Release();
        }
    }
}
