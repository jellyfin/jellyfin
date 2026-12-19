using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.IO;
using Emby.Server.Implementations.Library;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using Jellyfin.Scanner.Tests.PostProcessing;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

[Collection(LegacyScannerTests.Name)]
public class LibraryMonitorTests
{
    private const string A = "A (2000)/A (2000).mkv";
    private const string B = "B (2000)/B (2000).mkv";
    private const string C = "B (2000)/extras/C.mkv";

    private readonly ManualClock _clock = new(DateTime.UtcNow);

    [Fact]
    public async Task FileAddedDuringALongScan_ShowsUpAfterItWithoutAnotherFullScan()
    {
        using var isLongScanBusy = new ManualResetEventSlim();
        using var canLongScanGoOn = new ManualResetEventSlim();
        var library = new FixtureLibrary("Movies", CollectionType.movies, A + "\n" + B);
        library.SetMetadata(A, _ =>
        {
            isLongScanBusy.Set();
            canLongScanGoOn.Wait(TimeSpan.FromSeconds(20));
        });
        await using var host = await CreateAsync(library);
        var results = new ConcurrentQueue<ScanResult>();
        var bothEnded = new TaskCompletionSource();
        host.Scanner.ScanCompleted += (_, e) =>
        {
            results.Enqueue(e.Result);
            if (results.Count == 2)
            {
                bothEnded.SetResult();
            }
        };

        var longScan = host.Scanner.RunAsync(new ScanRequest { Mode = ScanMode.Full }, null, TestContext.Current.CancellationToken);
        Assert.True(isLongScanBusy.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));

        // The folder has been searched already.
        host.AddFile(C);
        host.GetService<LibraryMonitor>().ReportFileSystemChanged(host.GetPath(C));
        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Empty(results);

        canLongScanGoOn.Set();
        Assert.Equal((ScanStatus.Completed, 2), ((await longScan).Status, (await longScan).ItemsAdded));
        await bothEnded.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        Assert.Equal(host.GetItem<Movie>(B).Id, host.GetItems().Single(i => i.Path == host.GetPath(C)).OwnerId);
        var second = results.Last();
        Assert.Equal((ScanMode.Path, 1, 1), (second.Request.Mode, second.FilesScanned, second.ItemsAdded));
        Assert.Empty(host.Errors);
    }

    [Fact]
    public async Task WhatTheScannerWritesItself_IsIgnored()
    {
        var queue = new Mock<IFileChangeQueue>();
        await using var host = await CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, A + "\n" + B), queue.Object);
        var monitor = host.GetService<LibraryMonitor>();
        var nfo = host.GetPath("A (2000)/A (2000).nfo");

        monitor.ReportFileSystemChangeBeginning(nfo);
        monitor.ReportFileSystemChanged(nfo);
        monitor.ReportFileSystemChanged(host.GetPath("A (2000)"));
        Assert.Empty(queue.Invocations);

        monitor.ReportFileSystemChanged(host.GetPath(B));
        queue.Verify(q => q.Add(host.GetPath(B)), Times.Once);
    }

    [Fact]
    public async Task WithoutTheNewScanner_NothingIsQueued()
    {
        var queue = new Mock<IFileChangeQueue>();
        await using var host = await CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, A), queue.Object);
        host.ScannerOptions.UseNewScanner = false;

        host.GetService<LibraryMonitor>().ReportFileSystemChanged(host.GetPath(A));
        Assert.Empty(queue.Invocations);
    }

    [Fact]
    public void Start_WhileItRuns_DoesNotListenTwice()
    {
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(m => m.RootFolder).Returns(new AggregateFolder { Children = [] });
        var monitor = new LibraryMonitor(
            NullLogger<LibraryMonitor>.Instance,
            libraryManager.Object,
            Mock.Of<IServerConfigurationManager>(),
            new InMemoryFileSystem(),
            Mock.Of<IDirectoryService>(),
            Mock.Of<IHostApplicationLifetime>(),
            new DotIgnoreIgnoreRule(),
            Mock.Of<IFileChangeQueue>());

        monitor.Start();
        monitor.Start();

        var folder = new Folder();
        libraryManager.Raise(m => m.ItemAdded += null, libraryManager.Object, new ItemChangeEventArgs { Item = folder, Parent = new AggregateFolder() });
        libraryManager.Verify(m => m.GetLibraryOptions(folder), Times.Once);

        monitor.Stop();
        libraryManager.Raise(m => m.ItemAdded += null, libraryManager.Object, new ItemChangeEventArgs { Item = folder, Parent = new AggregateFolder() });
        libraryManager.Verify(m => m.GetLibraryOptions(folder), Times.Once);
    }

    private Task<PersistenceHost> CreateAsync(FixtureLibrary library, IFileChangeQueue? queue = null)
        => PersistenceHost.CreateAsync(library, services =>
        {
            services.AddSingleton<TimeProvider>(_clock);
            services.AddSingleton<LibraryMonitor>();
            if (queue is not null)
            {
                services.AddSingleton(queue);
            }
        });
}
