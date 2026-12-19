using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Scanner.Orchestration.Monitor;
using Jellyfin.Scanner.Tests.PostProcessing;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

public sealed class FileChangeQueueTests : IDisposable
{
    private readonly ManualClock _clock = new(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    private readonly Mock<ILibraryManager> _libraryManager = new();
    private readonly List<ScanRequest> _requests = [];
    private readonly Mock<ILibraryScanner> _scanner = new();
    private readonly FileChangeQueue _queue;

    public FileChangeQueueTests()
    {
        _scanner.Setup(s => s.QueueScan(It.IsAny<ScanRequest>())).Returns((ScanRequest r) =>
        {
            _requests.Add(r);
            return _requests.Count == 1 ? Task.FromException<ScanResult>(new InvalidOperationException("Broken")) : Task.FromResult(new ScanResult { Request = r });
        });
        _queue = new FileChangeQueue(
            new Lazy<ILibraryScanner>(_scanner.Object),
            _libraryManager.Object,
            Mock.Of<IServerConfigurationManager>(c => c.Configuration == new ServerConfiguration { LibraryMonitorDelay = 60 }),
            _clock,
            NullLogger<FileChangeQueue>.Instance);
    }

    public void Dispose() => _queue.Dispose();

    [Fact]
    public void ChangesInOneFolder_WaitUntilItIsQuiet()
    {
        _queue.Add("/media/Show/1.mkv");
        for (var i = 0; i < 10; i++)
        {
            Advance(30);
            _queue.Add("/media/Show/2.mkv");
        }

        Advance(59);
        Assert.Empty(_requests);
        Advance(1);
        var request = Assert.Single(_requests);
        Assert.Equal(ScanMode.Path, request.Mode);
        Assert.Equal(["/media/Show/1.mkv", "/media/Show/2.mkv"], request.RootPaths.Order());

        Advance(1000);
        Assert.Single(_requests);
        _queue.Add("/media/Show/1.mkv");
        Advance(60);
        Assert.Equal(["/media/Show/1.mkv"], _requests[1].RootPaths);
    }

    [Fact]
    public void NewFolder_WaitsForTheFilesInIt()
    {
        _queue.Add("/media/Show/");
        Advance(50);
        _queue.Add("/media/Show/Season 1/1.mkv");
        Advance(10);
        Assert.Empty(_requests);
        Advance(49);
        Assert.Empty(_requests);
        Advance(1);
        Assert.Equal(["/media/Show", "/media/Show/Season 1/1.mkv"], Assert.Single(_requests).RootPaths.Order());
    }

    [Fact]
    public void BusyFolder_DoesNotHoldUpOthers()
    {
        _queue.Add("/media/A/a.mkv");
        Advance(20);
        _queue.Add("/media/B/b.mkv");
        Advance(30);
        _queue.Add("/media/C/c.mkv");
        Advance(10);

        // B is almost ready, C is not.
        Assert.Equal(["/media/A/a.mkv", "/media/B/b.mkv"], Assert.Single(_requests).RootPaths.Order());
        Advance(49);
        Assert.Single(_requests);
        Advance(1);
        Assert.Equal(["/media/C/c.mkv"], _requests[1].RootPaths);
    }

    [Fact]
    public void LegacyScan_IsWaitedFor()
    {
        _libraryManager.Setup(m => m.IsScanRunning).Returns(true);
        _queue.Add("/media/a.mkv");
        Advance(600);
        Assert.Empty(_requests);
        _libraryManager.Setup(m => m.IsScanRunning).Returns(false);
        Advance(60);
        Assert.Single(_requests);
    }

    [Fact]
    public void ScanOfNewScanner_IsNotWaitedFor()
    {
        // The library manager reports it too, but the scanner has a queue.
        _libraryManager.Setup(m => m.IsScanRunning).Returns(true);
        _scanner.Setup(s => s.IsScanRunning).Returns(true);
        _queue.Add("/media/a.mkv");
        Advance(60);
        Assert.Single(_requests);
    }

    [Fact]
    public async Task ChangesFromManyThreads_AreNotLost()
    {
        var paths = Enumerable.Range(0, 4000).Select(i => $"/media/{i % 50}/{i}.mkv").ToList();
        var adding = Parallel.ForEachAsync(paths, TestContext.Current.CancellationToken, (path, _) =>
        {
            _queue.Add(path);
            return ValueTask.CompletedTask;
        });
        while (!adding.IsCompleted)
        {
            Advance(60);
        }

        await adding;
        Advance(60);
        Advance(60);
        Assert.Equal(paths.Order(), _requests.SelectMany(r => r.RootPaths).Order());
    }

    private void Advance(int seconds) => _clock.Advance(TimeSpan.FromSeconds(seconds));
}
