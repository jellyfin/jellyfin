using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Orchestration.Queue;
using Jellyfin.Scanner.Threading;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// Scans that run until the test ends them.
/// </summary>
internal sealed class FakeScanRunner : IScanRunner, IDisposable
{
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<ScanStatus>> _running = new();
    private readonly ReaderWriterLockSlim _lock = new();

    public FakeScanRunner(params Guid[] libraries)
    {
        Libraries = libraries;
    }

    public IReadOnlyList<Guid> Libraries { get; }

    /// <summary>
    /// Gets the libraries of paths and items.
    /// </summary>
    public Dictionary<object, Guid> LibrariesByContent { get; } = [];

    /// <summary>
    /// Gets the items outside an item that a refresh of it includes.
    /// </summary>
    public Dictionary<Guid, Guid[]> IncludedItems { get; } = [];

    /// <summary>
    /// Gets the requests that were started, in order.
    /// </summary>
    public List<ScanRequest> Started { get; } = [];

    /// <summary>
    /// Gets a value indicating whether two scans or two refreshes of a library ran at the same time.
    /// </summary>
    public bool HasOverlap { get; private set; }

    public ScanTargets GetTargets(ScanRequest request)
    {
        IReadOnlyCollection<Guid> itemIds = request.Mode is ScanMode.EnrichMetadata or ScanMode.EnrichImages
            ? request.ItemIds.SelectMany(i => IncludedItems.GetValueOrDefault(i, []).Prepend(i)).ToHashSet()
            : [];
        return new ScanTargets(GetLibraryIds(request), itemIds);
    }

    private IReadOnlySet<Guid> GetLibraryIds(ScanRequest request)
        => request.Mode switch
        {
            ScanMode.ScanPaths => request.RootPaths.Select(p => LibrariesByContent[p]).ToHashSet(),
            ScanMode.EnrichMetadata or ScanMode.EnrichImages => request.ItemIds.Select(i => LibrariesByContent[i]).ToHashSet(),
            _ => (request.LibraryIds.Count == 0 ? Libraries : request.LibraryIds).ToHashSet()
        };

    public async Task<ScanResult> RunAsync(ScanRequest request, Action<ScanProgress> report, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<ScanStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (_lock.Write())
        {
            HasOverlap |= Started.Any(r => _running.ContainsKey(r.CorrelationId) && RequestMerger.IsRefresh(r) == RequestMerger.IsRefresh(request) && GetLibraryIds(r).Overlaps(GetLibraryIds(request)));
            _running[request.CorrelationId] = completion;
            Started.Add(request);
        }

        await using var registration = cancellationToken.Register(() => completion.TrySetResult(ScanStatus.Cancelled));
        report(new ScanProgress { CorrelationId = request.CorrelationId, Percent = 50 });
        var status = await completion.Task;
        _running.TryRemove(request.CorrelationId, out _);
        return new ScanResult { Request = request, Status = status, ItemsAdded = 1 };
    }

    /// <summary>
    /// Waits until a number of scans has been started in total.
    /// </summary>
    /// <param name="count">The number.</param>
    /// <returns>The last one.</returns>
    public async Task<ScanRequest> WaitForStartAsync(int count)
    {
        for (var i = 0; i < 1000; i++)
        {
            using (_lock.Read())
            {
                if (Started.Count >= count)
                {
                    Assert.Equal(count, Started.Count);
                    return Started[^1];
                }
            }

            await Task.Delay(5);
        }

        throw new TimeoutException($"Only {Started.Count} scans were started.");
    }

    public void End(ScanRequest request, ScanStatus status = ScanStatus.Completed) => _running[request.CorrelationId].SetResult(status);

    /// <summary>
    /// Ends everything that runs. A refresh can have started next to a scan at any time.
    /// </summary>
    /// <returns>The number of scans that were ended.</returns>
    public int EndAll() => _running.Values.Count(r => r.TrySetResult(ScanStatus.Completed));

    public void Dispose() => _lock.Dispose();
}
