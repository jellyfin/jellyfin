using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.FileScan.Ignore;
using Jellyfin.Scanner.Orchestration.Monitor;
using Jellyfin.Scanner.Orchestration.Pipeline;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.PostProcessing;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

public sealed class FileChangeQueueTests : IDisposable
{
    private readonly ManualClock _clock = new(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    private readonly Mock<ILibraryManager> _libraryManager = new();
    private readonly InMemoryFileSystem _fileSystem = new();
    private readonly Dictionary<string, string> _ignoreFiles = [];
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
        _libraryManager.Setup(m => m.GetUserRootFolder()).Returns(new UserRootFolder
        {
            Children = [new CollectionFolder { Id = Guid.NewGuid(), Name = "Media", PhysicalLocationsList = [GetPath("/media")] }]
        });
        _libraryManager.Setup(m => m.GetItemIds(It.IsAny<InternalItemsQuery>())).Returns([]);
        _libraryManager.Setup(m => m.GetLibraryOptions(It.IsAny<BaseItem>())).Returns(new LibraryOptions());
        var rule = new Mock<IScanIgnoreRule>();
        rule.Setup(r => r.ShouldIgnore(It.IsAny<FileSystemMetadata>(), It.IsAny<ScanContext>())).Returns((FileSystemMetadata f, ScanContext _) => f.Extension switch
        {
            ".ignored" => true,
            ".broken" => throw new InvalidOperationException("Broken"),
            _ => false
        });
        _queue = new FileChangeQueue(
            new Lazy<ILibraryScanner>(_scanner.Object),
            new ScanLibraries(_libraryManager.Object, _fileSystem),
            new FileScanScopeFactory([]),
            new ScanIgnoreRuleSet([rule.Object, new DotIgnoreFileRule(_fileSystem, p => _ignoreFiles.TryGetValue(p, out var text) ? text : throw new IOException("Unreadable"))], NullLogger<ScanIgnoreRuleSet>.Instance),
            _fileSystem,
            Mock.Of<IServerConfigurationManager>(c => c.Configuration == new ServerConfiguration { LibraryMonitorDelay = 60 }),
            _clock,
            NullLogger<FileChangeQueue>.Instance);
    }

    public void Dispose() => _queue.Dispose();

    [Fact]
    public void ChangesInOneFolder_WaitUntilItIsQuiet()
    {
        _queue.Add(GetPath("/media/Show/1.mkv"));
        for (var i = 0; i < 10; i++)
        {
            Advance(30);
            _queue.Add(GetPath("/media/Show/2.mkv"));
        }

        Advance(59);
        Assert.Empty(_requests);
        Advance(1);
        var request = Assert.Single(_requests);
        Assert.Equal(ScanMode.ScanPaths, request.Mode);
        Assert.Equal([GetPath("/media/Show/1.mkv"), GetPath("/media/Show/2.mkv")], request.RootPaths.Order());

        Advance(1000);
        Assert.Single(_requests);
        _queue.Add(GetPath("/media/Show/1.mkv"));
        Advance(60);
        Assert.Equal([GetPath("/media/Show/1.mkv")], _requests[1].RootPaths);
    }

    [Fact]
    public void NewFolder_WaitsForTheFilesInIt()
    {
        _queue.Add(GetPath("/media/Show/"));
        Advance(50);
        _queue.Add(GetPath("/media/Show/Season 1/1.mkv"));
        Advance(10);
        Assert.Empty(_requests);
        Advance(49);
        Assert.Empty(_requests);
        Advance(1);
        Assert.Equal([GetPath("/media/Show"), GetPath("/media/Show/Season 1/1.mkv")], Assert.Single(_requests).RootPaths.Order());
    }

    [Fact]
    public void BusyFolder_DoesNotHoldUpOthers()
    {
        _queue.Add(GetPath("/media/A/a.mkv"));
        Advance(20);
        _queue.Add(GetPath("/media/B/b.mkv"));
        Advance(30);
        _queue.Add(GetPath("/media/C/c.mkv"));
        Advance(10);

        // B is almost ready, C is not.
        Assert.Equal([GetPath("/media/A/a.mkv"), GetPath("/media/B/b.mkv")], Assert.Single(_requests).RootPaths.Order());
        Advance(49);
        Assert.Single(_requests);
        Advance(1);
        Assert.Equal([GetPath("/media/C/c.mkv")], _requests[1].RootPaths);
    }

    [Fact]
    public void IgnoredFiles_AreNotScannedAndHoldUpNothing()
    {
        _queue.Add(GetPath("/media/Show/1.mkv"));
        for (var i = 0; i < 6; i++)
        {
            Advance(10);
            _queue.Add(GetPath("/media/Show/2.ignored"));
        }

        Assert.Equal([GetPath("/media/Show/1.mkv")], Assert.Single(_requests).RootPaths);
        Advance(600);
        Assert.Single(_requests);
    }

    [Fact]
    public void IgnoreFile_IsReadAgainForEveryChange()
    {
        _fileSystem.AddFile(GetPath("/media/Show/1.mkv"));
        _fileSystem.AddFile(GetPath("/media/Show/.ignore"));
        _ignoreFiles[GetPath("/media/Show/.ignore")] = "*.mkv";
        _queue.Add(GetPath("/media/Show/1.mkv"));
        Advance(60);
        Assert.Empty(_requests);

        _ignoreFiles[GetPath("/media/Show/.ignore")] = "*.avi";
        _queue.Add(GetPath("/media/Show/1.mkv"));
        Advance(60);
        Assert.Single(_requests);
    }

    [Fact]
    public void UnreadableIgnoreFile_LeavesItToTheScan()
    {
        _fileSystem.AddFile(GetPath("/media/Show/1.mkv"));
        _fileSystem.AddFile(GetPath("/media/Show/.ignore"));
        _queue.Add(GetPath("/media/Show/1.mkv"));
        Advance(60);
        Assert.Single(_requests);
    }

    // A rule of a plugin can throw anything. Like for an unreadable file, the scan finds out what to do.
    [Fact]
    public void BrokenRule_LosesNoChanges()
    {
        _queue.Add(GetPath("/media/Movie/1.mkv"));
        _queue.Add(GetPath("/media/Show/1.broken"));
        _queue.Add(GetPath("/media/Show/2.ignored"));
        Advance(60);
        Assert.Equal([GetPath("/media/Movie/1.mkv"), GetPath("/media/Show/1.broken")], Assert.Single(_requests).RootPaths.Order());
    }

    [Fact]
    public void BrokenRule_DoesNotHoldUpEarlierChanges()
    {
        _queue.Add(GetPath("/media/A/a.mkv"));
        Advance(50);
        _queue.Add(GetPath("/media/B/b.mkv"));
        Advance(10);
        Assert.Equal([GetPath("/media/A/a.mkv")], Assert.Single(_requests).RootPaths);

        _queue.Add(GetPath("/media/C/c.broken"));
        Advance(50);
        Assert.Equal([GetPath("/media/B/b.mkv"), GetPath("/media/C/c.broken")], _requests[1].RootPaths.Order());
    }

    [Fact]
    public void RunningScan_IsNotWaitedFor()
    {
        // The library manager reports it too, but the scanner has a queue.
        _libraryManager.Setup(m => m.IsScanRunning).Returns(true);
        _scanner.Setup(s => s.IsScanRunning).Returns(true);
        _queue.Add(GetPath("/media/a.mkv"));
        Advance(60);
        Assert.Single(_requests);
    }

    [Fact]
    public async Task ChangesFromManyThreads_AreNotLost()
    {
        var paths = Enumerable.Range(0, 4000).Select(i => GetPath($"/media/{i % 50}/{i}.mkv")).ToList();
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

    // As the operating system writes it, because the folders above a file are looked up.
    private static string GetPath(string path) => Path.GetFullPath(path);

    private void Advance(int seconds) => _clock.Advance(TimeSpan.FromSeconds(seconds));
}
