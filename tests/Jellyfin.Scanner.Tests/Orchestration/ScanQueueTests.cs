using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Orchestration.Queue;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

public sealed class ScanQueueTests : IDisposable
{
    private static readonly Guid _movies = Guid.NewGuid();
    private static readonly Guid _shows = Guid.NewGuid();

    private readonly FakeScanRunner _runner = new(_movies, _shows);
    private readonly ScanQueue _queue;

    public ScanQueueTests()
    {
        _runner.LibrariesByContent["/movies/a"] = _movies;
        _runner.LibrariesByContent["/movies/b"] = _movies;
        _runner.LibrariesByContent["/shows/a"] = _shows;
        _queue = new ScanQueue(_runner, NullLogger<ScanQueue>.Instance);
    }

    public void Dispose()
    {
        _queue.Dispose();
        _runner.Dispose();
    }

    [Fact]
    public async Task SameLibrary_RunsOneAfterTheOther_OthersAtTheSameTime()
    {
        var first = _queue.AddAsync(Walk(_movies));
        await _runner.WaitForStartAsync(1);
        var second = _queue.AddAsync(Walk(_movies));
        var other = _queue.AddAsync(Walk(_shows));

        Assert.Equal([_shows], (await _runner.WaitForStartAsync(2)).LibraryIds);
        Assert.True(_queue.IsRunning);
        Assert.False(second.IsCompleted);

        _runner.End(_runner.Started[0]);
        Assert.Equal(ScanStatus.Completed, (await first).Status);
        _runner.End(await _runner.WaitForStartAsync(3));
        _runner.End(_runner.Started[1]);
        Assert.All(await Task.WhenAll(second, other), r => Assert.Equal((ScanStatus.Completed, 1), (r.Status, r.ItemsAdded)));
        Assert.False(_queue.IsRunning);
    }

    [Fact]
    public async Task GetScans_RunningThenWaitingInOrder()
    {
        Assert.Empty(_queue.GetScans());
        var running = await StartAsync(_movies);
        var normal = Paths("/movies/a");
        var urgent = Walk(_movies) with { Mode = ScanMode.ScanAll, Priority = RefreshPriority.High, RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllMetadata = true } };
        _ = _queue.AddAsync(normal with { RefreshOptions = new ScanRefreshOptions { EnableRemoteProviders = false } });
        _ = _queue.AddAsync(urgent);

        // It is started before it reports anything.
        while (_queue.GetScans()[0].Progress is null)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        var scans = _queue.GetScans();
        Assert.Equal([running.CorrelationId, urgent.CorrelationId, normal.CorrelationId], scans.Select(s => s.Request.CorrelationId));
        Assert.Equal([true, false, false], scans.Select(s => s.StartedUtc is not null));
        Assert.Equal([50d, null, null], scans.Select(s => s.Progress?.Percent));
        Assert.All(scans, s => Assert.Equal([_movies], s.LibraryIds));

        for (var i = 1; i <= 3; i++)
        {
            _runner.End(await _runner.WaitForStartAsync(i));
        }

        while (_queue.IsRunning)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.Empty(_queue.GetScans());
    }

    [Fact]
    public async Task GetScans_ListTheItemsThatRefreshesInclude()
    {
        var (artist, album, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _runner.LibrariesByContent[artist] = _movies;
        _runner.LibrariesByContent[other] = _movies;
        _runner.IncludedItems[artist] = [album];
        var running = await StartRefreshAsync();
        _ = _queue.AddAsync(new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [artist] });
        _ = _queue.AddAsync(new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [other] });

        // The two refreshes wait as one.
        var scans = _queue.GetScans();
        Assert.Equal(2, scans.Count);
        Assert.Equal(running.ItemIds, scans[0].ItemIds);
        Assert.Equal(new HashSet<Guid> { artist, album, other }, scans[1].ItemIds.ToHashSet());

        Assert.Equal(1, await RunAllAsync(running));
    }

    [Fact]
    public async Task GetScans_CancelledScanIsStoppingUntilItEnds()
    {
        // The scan waits for its listeners, so it cannot end before it may go on.
        using var isBusy = new SemaphoreSlim(0);
        using var canGoOn = new ManualResetEventSlim();
        _queue.ProgressChanged += (_, _) =>
        {
            isBusy.Release();
            canGoOn.Wait(TimeSpan.FromSeconds(30));
        };
        using var cancellation = new CancellationTokenSource();
        var scan = _queue.RunAsync(Walk(_movies), null, cancellation.Token);
        try
        {
            Assert.True(await isBusy.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
            Assert.False(Assert.Single(_queue.GetScans()).IsStopping);

            await cancellation.CancelAsync();
            Assert.True(Assert.Single(_queue.GetScans()).IsStopping);
        }
        finally
        {
            canGoOn.Set();
        }

        Assert.Equal(ScanStatus.Cancelled, (await scan).Status);
        Assert.Empty(_queue.GetScans());
    }

    [Theory]
    [InlineData(ScanMode.ScanAll)]
    [InlineData(ScanMode.ScanChanged)]
    public async Task PathInWaitingScan_IsDropped(ScanMode mode)
    {
        var running = await StartAsync(_movies);
        var all = _queue.AddAsync(new ScanRequest { Mode = mode });
        var request = Paths("/movies/a");
        var path = _queue.AddAsync(request);

        _runner.End(running);
        Assert.Equal(mode, (await _runner.WaitForStartAsync(2)).Mode);
        _runner.End(_runner.Started[1]);

        Assert.Equal(ScanStatus.Completed, (await all).Status);
        var result = await path;
        Assert.Same(request, result.Request);
        Assert.Equal((ScanStatus.Coalesced, 1), (result.Status, result.ItemsAdded));
        Assert.Equal(2, _runner.Started.Count);
    }

    [Fact]
    public async Task PathInRunningScan_RunsAfterIt()
    {
        var running = await StartAsync(_movies);
        var path = _queue.AddAsync(Paths("/movies/a"));
        Assert.Single(_runner.Started);

        _runner.End(running);
        _runner.End(await _runner.WaitForStartAsync(2));
        Assert.Equal(ScanStatus.Completed, (await path).Status);
    }

    [Fact]
    public async Task PathsOfSameLibrary_AreMerged()
    {
        var running = await StartAsync(_movies);
        var runningShows = await StartAsync(_shows);
        var a = _queue.AddAsync(Paths("/movies/a"));
        var shows = _queue.AddAsync(Paths("/shows/a"));
        var b = _queue.AddAsync(Paths("/movies/b", "/movies/a"));

        _runner.End(running);
        var merged = await _runner.WaitForStartAsync(3);
        Assert.Equal(["/movies/a", "/movies/b"], merged.RootPaths);
        _runner.End(merged);
        Assert.Equal([ScanStatus.Completed, ScanStatus.Coalesced], (await Task.WhenAll(a, b)).Select(r => r.Status));

        Assert.False(shows.IsCompleted);
        _runner.End(runningShows);
        _runner.End(await _runner.WaitForStartAsync(4));
        Assert.Equal(["/shows/a"], (await shows).Request.RootPaths);
    }

    [Fact]
    public async Task PathThatJoinsTwoLibraries_MergesAll()
    {
        var running = await StartAsync(_movies, _shows);
        Task[] tasks = [_queue.AddAsync(Paths("/movies/a")), _queue.AddAsync(Paths("/shows/a")), _queue.AddAsync(Paths("/movies/b", "/shows/a"))];
        _runner.End(running);
        var merged = await _runner.WaitForStartAsync(2);

        Assert.Equal(["/movies/a", "/movies/b", "/shows/a"], merged.RootPaths.Order());
        _runner.End(merged);
        await Task.WhenAll(tasks);
    }

    [Fact]
    public async Task OtherOptions_AreNotMerged()
    {
        var replaceAll = new ScanRefreshOptions { ReplaceAllMetadata = true, MetadataRefreshMode = MetadataRefreshMode.FullRefresh };
        var offline = new ScanRefreshOptions { EnableRemoteProviders = false };
        var running = await StartAsync(_movies);
        _ = _queue.AddAsync(Walk(_movies) with { RefreshOptions = offline });
        _ = _queue.AddAsync(Paths("/movies/a"));
        _ = _queue.AddAsync(Paths("/movies/a") with { RefreshOptions = replaceAll });
        Assert.Equal(3, await RunAllAsync(running));

        // One that does more than what was asked for is fine.
        running = await StartAsync(_movies);
        _ = _queue.AddAsync(Walk(_movies) with { RefreshOptions = replaceAll });
        _ = _queue.AddAsync(Paths("/movies/a"));
        Assert.Equal(1, await RunAllAsync(running));
    }

    [Theory]
    [InlineData(ScanMode.ScanAll, ScanMode.ScanChanged, 1)]
    [InlineData(ScanMode.ScanChanged, ScanMode.ScanAll, 1)]
    [InlineData(ScanMode.ScanAll, ScanMode.ScanAll, 1)]
    [InlineData(ScanMode.ScanAll, ScanMode.EnrichMetadata, 2)]
    [InlineData(ScanMode.EnrichMetadata, ScanMode.EnrichImages, 2)]
    [InlineData(ScanMode.EnrichMetadata, ScanMode.EnrichMetadata, 1)]
    public async Task Modes_AreMergedIfOneDoesTheOther(ScanMode first, ScanMode second, int expectedScans)
    {
        var items = new[] { Guid.NewGuid(), Guid.NewGuid() };
        Array.ForEach(items, i => _runner.LibrariesByContent[i] = _movies);
        var running = await (first == ScanMode.EnrichMetadata ? StartRefreshAsync() : StartAsync(_movies));
        _ = _queue.AddAsync(Create(first, items[0]));
        _ = _queue.AddAsync(Create(second, items[1]));

        Assert.Equal(expectedScans, await RunAllAsync(running));
        if (expectedScans == 1)
        {
            var merged = _runner.Started[1];
            Assert.Equal(first == ScanMode.EnrichMetadata ? ScanMode.EnrichMetadata : ScanMode.ScanAll, merged.Mode);
            Assert.Equal(first == ScanMode.EnrichMetadata ? items : [], merged.ItemIds);
        }

        static ScanRequest Create(ScanMode mode, Guid item)
            => mode is ScanMode.ScanAll or ScanMode.ScanChanged
                ? new ScanRequest { Mode = mode, LibraryIds = [_movies] }
                : new ScanRequest { Mode = mode, ItemIds = [item] };
    }

    // A scan can take hours. Two refreshes of the same library still run one after the other, and so do two scans.
    [Theory]
    [InlineData(ScanMode.EnrichMetadata)]
    [InlineData(ScanMode.EnrichImages)]
    public async Task Refresh_RunsNextToAScan(ScanMode mode)
    {
        var item = Guid.NewGuid();
        _runner.LibrariesByContent[item] = _movies;
        var scan = await StartAsync(_movies);
        _ = _queue.AddAsync(Paths("/movies/a"));

        var refresh = _queue.RunAsync(new ScanRequest { Mode = mode, ItemIds = [item] }, null, TestContext.Current.CancellationToken);
        var started = await _runner.WaitForStartAsync(2);

        Assert.Equal(mode, started.Mode);
        _runner.End(started);
        Assert.Equal(ScanStatus.Completed, (await refresh).Status);
        Assert.Equal(2, _runner.Started.Count);
        Assert.Equal(1, await RunAllAsync(scan));
    }

    [Fact]
    public async Task UrgentItem_DoesNotWaitForManyOthers()
    {
        var items = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        Array.ForEach(items, i => _runner.LibrariesByContent[i] = _movies);
        var running = await StartRefreshAsync();
        _ = _queue.AddAsync(new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [items[0]], Priority = RefreshPriority.Low });
        _ = _queue.AddAsync(new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [items[2]] });
        _ = _queue.AddAsync(new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [items[1]], Priority = RefreshPriority.High });

        Assert.Equal(3, await RunAllAsync(running));
        Assert.Equal([RefreshPriority.Normal, RefreshPriority.High, RefreshPriority.Normal, RefreshPriority.Low], _runner.Started.Select(r => r.Priority));
        Assert.Equal([items[1]], _runner.Started[1].ItemIds);
    }

    [Fact]
    public async Task MergedScan_IsAsUrgentAsTheMostUrgentPart()
    {
        var running = await StartAsync(_movies);
        _ = _queue.AddAsync(Walk(_movies) with { Priority = RefreshPriority.Low });
        _ = _queue.AddAsync(Paths("/movies/a") with { RefreshOptions = new ScanRefreshOptions { ReplaceAllImages = true } });
        _ = _queue.AddAsync(Paths("/movies/b") with { Priority = RefreshPriority.High });

        await RunAllAsync(running);
        Assert.Equal([ScanMode.ScanChanged, ScanMode.ScanChanged, ScanMode.ScanPaths], _runner.Started.Select(r => r.Mode));
    }

    [Fact]
    public async Task ScanOfAllLibraries_IsNotOvertakenForever()
    {
        var running = await StartAsync(_movies);
        _ = _queue.AddAsync(new ScanRequest());
        _ = _queue.AddAsync(Paths("/shows/a") with { RefreshOptions = new ScanRefreshOptions { ReplaceAllImages = true }, Priority = RefreshPriority.Low });

        // The library is free, but the scan before it needs it.
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Single(_runner.Started);
        Assert.Equal(2, await RunAllAsync(running));
        Assert.Equal(ScanMode.ScanChanged, _runner.Started[1].Mode);
    }

    [Fact]
    public async Task NewLibrary_IsPartOfAScanOfAllLibraries()
    {
        _ = _queue.AddAsync(new ScanRequest());
        var running = await _runner.WaitForStartAsync(1);
        _ = _queue.AddAsync(Walk(Guid.NewGuid()));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Single(_runner.Started);
        Assert.Equal(1, await RunAllAsync(running));
    }

    [Fact]
    public async Task ItemInNoLibrary_DoesNotWait()
    {
        var person = Guid.NewGuid();
        _runner.LibrariesByContent[person] = Guid.Empty;
        _ = _queue.AddAsync(new ScanRequest());
        await _runner.WaitForStartAsync(1);
        _ = _queue.AddAsync(new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [person] });
        Assert.Equal([person], (await _runner.WaitForStartAsync(2)).ItemIds);
    }

    [Fact]
    public async Task DirectScan_ComesFirstAndReportsProgress()
    {
        var running = await StartAsync(_movies);
        _ = _queue.AddAsync(Paths("/movies/a") with { Priority = RefreshPriority.High, RefreshOptions = new ScanRefreshOptions { ReplaceAllImages = true } });
        var progress = new List<double>();
        var direct = _queue.RunAsync(Walk(_movies), new SynchronousProgress(progress.Add), TestContext.Current.CancellationToken);

        Assert.Equal(2, await RunAllAsync(running));
        Assert.Equal(ScanMode.ScanChanged, _runner.Started[1].Mode);
        Assert.Equal(ScanStatus.Completed, (await direct).Status);
        Assert.Equal([50], progress);
    }

    [Fact]
    public async Task CancelledDirectScan_LeavesTheRequestsOfOthers()
    {
        var running = await StartAsync(_movies);
        using var cancellation = new CancellationTokenSource();
        var direct = _queue.RunAsync(Walk(_movies), null, cancellation.Token);
        var path = _queue.AddAsync(Paths("/movies/a"));

        // While it waits.
        await cancellation.CancelAsync();
        Assert.Equal(ScanStatus.Cancelled, (await direct).Status);
        _runner.End(running);
        var pathScan = await _runner.WaitForStartAsync(2);
        Assert.Equal(ScanMode.ScanPaths, pathScan.Mode);

        // While it runs.
        using var secondCancellation = new CancellationTokenSource();
        direct = _queue.RunAsync(Walk(_movies), null, secondCancellation.Token);
        var other = _queue.AddAsync(Paths("/movies/b"));
        _runner.End(pathScan);
        Assert.Equal(ScanStatus.Completed, (await path).Status);
        await _runner.WaitForStartAsync(3);
        await secondCancellation.CancelAsync();
        Assert.Equal(ScanStatus.Cancelled, (await direct).Status);
        var last = await _runner.WaitForStartAsync(4);
        Assert.Equal(["/movies/b"], last.RootPaths);
        _runner.End(last);
        Assert.Equal(ScanStatus.Completed, (await other).Status);
    }

    [Fact]
    public async Task DirectScans_AreNotMerged()
    {
        var running = await StartAsync(_movies);
        using var cancellation = new CancellationTokenSource();
        var first = _queue.RunAsync(Walk(_movies), null, TestContext.Current.CancellationToken);
        var second = _queue.RunAsync(Walk(_movies), null, cancellation.Token);

        await cancellation.CancelAsync();
        Assert.Equal(ScanStatus.Cancelled, (await second).Status);
        Assert.False(first.IsCompleted);
        Assert.Equal(1, await RunAllAsync(running));
        Assert.Equal(ScanStatus.Completed, (await first).Status);
    }

    [Fact]
    public async Task FailedScan_IsReportedToEverybodyAndTheQueueGoesOn()
    {
        var running = await StartAsync(_movies);
        var all = _queue.AddAsync(Walk(_movies));
        var path = _queue.AddAsync(Paths("/movies/a"));
        _runner.End(running, ScanStatus.Failed);
        _runner.End(await _runner.WaitForStartAsync(2), ScanStatus.Failed);
        Assert.All(await Task.WhenAll(all, path), r => Assert.Equal(ScanStatus.Failed, r.Status));
    }

    [Fact]
    public async Task Stop_EndsEverything()
    {
        var running = _queue.AddAsync(Walk(_movies));
        await _runner.WaitForStartAsync(1);
        var waiting = _queue.AddAsync(Walk(_movies));
        await _queue.StopAsync();

        Assert.False(_queue.IsRunning);
        Assert.All(await Task.WhenAll(running, waiting, _queue.AddAsync(Walk(_shows))), r => Assert.Equal(ScanStatus.Cancelled, r.Status));
        Assert.Single(_runner.Started);
    }

    [Fact]
    public async Task Events_AreRaisedAroundEachScan()
    {
        var events = new ConcurrentQueue<string>();
        _queue.Starting += (_, _) => events.Enqueue($"Starting {_queue.IsRunning}");
        _queue.ProgressChanged += (_, e) => events.Enqueue($"Progress {e.Progress.Percent}");
        _queue.Completed += (_, e) => events.Enqueue($"Completed {e.Result.Status} {_queue.IsRunning}");
        _queue.Completed += (_, _) => throw new InvalidOperationException("Broken handler");

        var scan = _queue.AddAsync(Walk(_movies));
        _runner.End(await _runner.WaitForStartAsync(1));
        await scan;
        Assert.Equal(["Starting True", "Progress 50", "Completed Completed False"], events);
    }

    [Fact]
    public async Task ManyCallers_GetTheirResult_AndNothingOverlaps()
    {
        var random = new Random(1);
        var requests = Enumerable.Range(0, 400)
            .Select(i => random.Next(4) switch
            {
                0 => Walk(_movies),
                1 => new ScanRequest(),
                2 => Paths("/movies/a") with { RefreshOptions = new ScanRefreshOptions { ReplaceAllImages = i % 2 == 0 } },
                _ => Paths("/shows/a")
            })
            .ToList();
        var ending = new CancellationTokenSource();
        var ended = Task.Run(
            async () =>
            {
                var count = 0;
                while (!ending.IsCancellationRequested)
                {
                    if (_runner.Started.Count > count)
                    {
                        await Task.Delay(1, TestContext.Current.CancellationToken);
                        _runner.End(_runner.Started[count++]);
                    }
                    else
                    {
                        await Task.Yield();
                    }
                }
            },
            TestContext.Current.CancellationToken);

        var results = await Task.WhenAll(requests.Select(r => Task.Run(() => _queue.AddAsync(r), TestContext.Current.CancellationToken))).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await ending.CancelAsync();
        await ended;

        Assert.Equal(requests.Select(r => r.CorrelationId), results.Select(r => r.Request.CorrelationId));
        Assert.All(results, r => Assert.True(r.Status is ScanStatus.Completed or ScanStatus.Coalesced));
        Assert.Equal(_runner.Started.Count, results.Count(r => r.Status == ScanStatus.Completed));
        Assert.False(_runner.HasOverlap);
        Assert.False(_queue.IsRunning);
    }

    private static ScanRequest Walk(params Guid[] libraries) => new() { LibraryIds = libraries };

    private static ScanRequest Paths(params string[] paths) => new() { Mode = ScanMode.ScanPaths, RootPaths = paths };

    private async Task<ScanRequest> StartAsync(params Guid[] libraries)
    {
        var count = _runner.Started.Count;
        _ = _queue.AddAsync(Walk(libraries));
        return await _runner.WaitForStartAsync(count + 1);
    }

    private async Task<ScanRequest> StartRefreshAsync()
    {
        var item = Guid.NewGuid();
        _runner.LibrariesByContent[item] = _movies;
        _ = _queue.AddAsync(new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [item] });
        return await _runner.WaitForStartAsync(1);
    }

    // Ends a scan and all that wait, and counts those.
    private async Task<int> RunAllAsync(ScanRequest running)
    {
        _runner.End(running);
        var count = 0;
        for (var i = 0; _queue.IsRunning; i++)
        {
            Assert.True(i < 6000, "The queue does not get empty.");
            count += _runner.EndAll();
            await Task.Delay(5);
        }

        return count;
    }

    private sealed class SynchronousProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
