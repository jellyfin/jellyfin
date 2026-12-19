using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Orchestration.Monitor;

/// <summary>
/// Waits until nothing happens in a folder any more, for example because a copy is complete, and then requests a scan.
/// </summary>
/// <remarks>
/// Changes can come from many threads, so they are only noted. The timer sorts them by folder. It is started again when
/// that is done, so it never runs twice at the same time and nobody else touches the folders.
/// </remarks>
internal sealed class FileChangeQueue : IFileChangeQueue, IDisposable
{
    private static readonly StringComparer _pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly ConcurrentQueue<(string Path, long Timestamp)> _changes = new();
    private readonly Dictionary<string, FolderChanges> _folders = new(_pathComparer);
    private readonly Lazy<ILibraryScanner> _scanner;
    private readonly ILibraryManager _libraryManager;
    private readonly IServerConfigurationManager _configurationManager;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<FileChangeQueue> _logger;
    private readonly ITimer _timer;
    private int _isTimerActive;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileChangeQueue"/> class.
    /// </summary>
    /// <param name="scanner">The scanner. It needs the library monitor, which needs this class.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="configurationManager">The configuration manager.</param>
    /// <param name="timeProvider">The clock.</param>
    /// <param name="logger">The logger.</param>
    public FileChangeQueue(
        Lazy<ILibraryScanner> scanner,
        ILibraryManager libraryManager,
        IServerConfigurationManager configurationManager,
        TimeProvider timeProvider,
        ILogger<FileChangeQueue> logger)
    {
        _scanner = scanner;
        _libraryManager = libraryManager;
        _configurationManager = configurationManager;
        _timeProvider = timeProvider;
        _logger = logger;
        _timer = timeProvider.CreateTimer(_ => OnTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private TimeSpan Delay => TimeSpan.FromSeconds(Math.Max(0, _configurationManager.Configuration.LibraryMonitorDelay));

    /// <inheritdoc />
    public void Add(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        _changes.Enqueue((Path.TrimEndingDirectorySeparator(path), _timeProvider.GetTimestamp()));
        StartTimer();
    }

    /// <inheritdoc />
    public void Dispose() => _timer.Dispose();

    private void StartTimer()
    {
        if (Interlocked.Exchange(ref _isTimerActive, 1) == 0)
        {
            SetTimer(Delay);
        }
    }

    private void SetTimer(TimeSpan dueTime) => _timer.Change(dueTime, Timeout.InfiniteTimeSpan);

    private void OnTimer()
    {
        TimeSpan? nextCheck = null;
        try
        {
            SortChanges();
            (var paths, nextCheck) = TakeSettledPaths();
            if (paths.Count > 0)
            {
                _logger.LogInformation("Changes in {Paths} will be scanned", paths);
                _ = ScanAsync(paths);
            }
        }
#pragma warning disable CA1031 // Nothing catches an exception in a timer.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Error handling file system changes");
        }

        if (nextCheck is { } dueTime)
        {
            SetTimer(dueTime);
            return;
        }

        // A change that came before this did not start the timer.
        Interlocked.Exchange(ref _isTimerActive, 0);
        if (!_changes.IsEmpty)
        {
            StartTimer();
        }
    }

    private void SortChanges()
    {
        while (_changes.TryDequeue(out var change))
        {
            var (path, timestamp) = change;
            var folder = Path.GetDirectoryName(path) ?? path;
            if (!_folders.TryGetValue(folder, out var changes))
            {
                changes = new FolderChanges();
                _folders[folder] = changes;
            }

            changes.Paths.Add(path);
            changes.LastChange = timestamp;

            // A new folder is not ready as long as something in it changes.
            for (var parent = Path.GetDirectoryName(folder); !string.IsNullOrEmpty(parent); folder = parent, parent = Path.GetDirectoryName(parent))
            {
                if (_folders.TryGetValue(parent, out var outer) && outer.Paths.Contains(folder))
                {
                    outer.LastChange = timestamp;
                }
            }
        }
    }

    private (List<string> Paths, TimeSpan? NextCheck) TakeSettledPaths()
    {
        var delay = Delay;

        // The legacy scanner does not know about the queue of the new one.
        if (_libraryManager.IsScanRunning && !_scanner.Value.IsScanRunning)
        {
            return ([], delay > TimeSpan.Zero ? delay : TimeSpan.FromSeconds(1));
        }

        var now = _timeProvider.GetTimestamp();
        var ages = _folders.ToDictionary(f => f.Key, f => _timeProvider.GetElapsedTime(f.Value.LastChange, now), _pathComparer);
        var paths = new List<string>();

        // Once one is ready, those that soon will be go with it.
        if (ages.Values.Any(a => a >= delay))
        {
            foreach (var folder in ages.Where(a => a.Value >= delay / 2).Select(a => a.Key))
            {
                paths.AddRange(_folders[folder].Paths);
                _folders.Remove(folder);
                ages.Remove(folder);
            }
        }

        return (paths, ages.Count > 0 ? delay - ages.Values.Max() : null);
    }

    private async Task ScanAsync(IReadOnlyList<string> paths)
    {
        try
        {
            var result = await _scanner.Value.QueueScan(new ScanRequest { Mode = ScanMode.Path, RootPaths = paths }).ConfigureAwait(false);
            if (result.Error is not null)
            {
                _logger.LogError(result.Error, "Error scanning changes in {Paths}", paths);
            }
        }
#pragma warning disable CA1031 // Nobody waits for this task.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Error scanning changes in {Paths}", paths);
        }
    }

    /// <summary>
    /// What changed directly in a folder.
    /// </summary>
    private sealed class FolderChanges
    {
        public HashSet<string> Paths { get; } = new(_pathComparer);

        public long LastChange { get; set; }
    }
}
