using System;
using System.Threading;
using Jellyfin.Scanner.Threading;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Progress;

/// <summary>
/// Counts what a scan has done and works out how far it is.
/// </summary>
/// <remarks>
/// How much there is to do is only known once a library has been searched, so each library gets the same share. Within it,
/// finding the files is a small part and the items that were found are the rest. The percentage never goes down.
/// </remarks>
internal sealed class ScanProgressTracker : IDisposable
{
    private const double SearchShare = 0.1;
    private const double ItemsPercent = 95;
    private static readonly TimeSpan _interval = TimeSpan.FromMilliseconds(250);

    private readonly ReaderWriterLockSlim _lock = new();
    private readonly Guid _correlationId;
    private readonly Action<ScanProgress> _report;
    private readonly TimeProvider _timeProvider;

    private int _libraries = 1;
    private int _searchedLibraries;
    private int _itemsToDo;
    private int _itemsDone;
    private ScanProgress _current;
    private long? _lastReport;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScanProgressTracker"/> class.
    /// </summary>
    /// <param name="correlationId">The correlation ID of the scan.</param>
    /// <param name="report">Receives the progress, a few times per second at most.</param>
    /// <param name="timeProvider">The clock.</param>
    public ScanProgressTracker(Guid correlationId, Action<ScanProgress> report, TimeProvider timeProvider)
    {
        _correlationId = correlationId;
        _report = report;
        _timeProvider = timeProvider;
        _current = new ScanProgress { CorrelationId = correlationId };
    }

    /// <summary>
    /// Gets the current progress.
    /// </summary>
    public ScanProgress Current
    {
        get
        {
            using (_lock.Read())
            {
                return _current;
            }
        }
    }

    /// <summary>
    /// Sets how many libraries are searched.
    /// </summary>
    /// <param name="count">The number.</param>
    public void SetLibraries(int count) => Update(p => p, () => _libraries = Math.Max(1, count));

    /// <summary>
    /// Counts a file that was found.
    /// </summary>
    public void AddFile() => Update(p => p with { FilesFound = p.FilesFound + 1 });

    /// <summary>
    /// Counts a file that was identified.
    /// </summary>
    public void AddIdentified() => Update(p => p with { Identified = p.Identified + 1, Stage = Max(p.Stage, ScanStage.Identification) });

    /// <summary>
    /// Reports that all files of a library were found.
    /// </summary>
    /// <param name="itemCount">How many items of it go through the next stages.</param>
    public void AddSearchedLibrary(int itemCount)
        => Update(
            p => p with { Stage = Max(p.Stage, ScanStage.Aggregation) },
            () =>
            {
                _searchedLibraries++;
                _itemsToDo += itemCount;
            });

    /// <summary>
    /// Counts an item that was enriched.
    /// </summary>
    public void AddEnriched() => Update(p => p with { Enriched = p.Enriched + 1, Stage = Max(p.Stage, ScanStage.Enrichment) });

    /// <summary>
    /// Counts items that Stage 4 is done with.
    /// </summary>
    /// <param name="itemCount">How many items it got.</param>
    /// <param name="persisted">How many it wrote.</param>
    /// <param name="queued">How many post-processing jobs it queued.</param>
    public void AddPersisted(int itemCount, int persisted, int queued)
        => Update(
            p => p with
            {
                Persisted = p.Persisted + persisted,
                QueuedForPostProcessing = p.QueuedForPostProcessing + queued,
                Stage = Max(p.Stage, ScanStage.Persistence)
            },
            () => _itemsDone += itemCount);

    /// <summary>
    /// Reports how far the work at the end of the scan is, after all items are done.
    /// </summary>
    /// <param name="percent">The progress of that work, from 0 to 100.</param>
    public void SetEndProgress(double percent)
        => Update(p => p with { Percent = Math.Max(p.Percent, ItemsPercent + (Math.Clamp(percent, 0, 100) * (100 - ItemsPercent) / 100)) }, isAlwaysReported: percent >= 100);

    /// <inheritdoc />
    public void Dispose() => _lock.Dispose();

    private static ScanStage Max(ScanStage a, ScanStage b) => a > b ? a : b;

    private void Update(Func<ScanProgress, ScanProgress> change, Action? countTotals = null, bool isAlwaysReported = false)
    {
        // Reported under the lock, so that nobody gets an older state after a newer one.
        using (_lock.Write())
        {
            countTotals?.Invoke();
            var progress = change(_current);
            _current = progress with { Percent = Math.Max(progress.Percent, GetPercent(progress)) };

            var now = _timeProvider.GetTimestamp();
            if (isAlwaysReported || _lastReport is not { } last || _timeProvider.GetElapsedTime(last, now) >= _interval)
            {
                _lastReport = now;
                _report(_current);
            }
        }
    }

    private double GetPercent(ScanProgress progress)
    {
        // Getting the metadata takes most of the time, but an item only counts in full once it is stored.
        var done = _itemsToDo == 0 ? 1 : Math.Min(1, ((0.9 * Math.Min(progress.Enriched, _itemsToDo)) + (0.1 * _itemsDone)) / _itemsToDo);
        return ItemsPercent * _searchedLibraries / _libraries * (SearchShare + ((1 - SearchShare) * done));
    }
}
