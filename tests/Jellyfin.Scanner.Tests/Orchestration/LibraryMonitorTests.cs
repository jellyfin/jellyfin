using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.IO;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using Jellyfin.Scanner.Tests.PostProcessing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

[Collection(ServerHostTests.Name)]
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

        var longScan = host.Scanner.RunAsync(new ScanRequest { Mode = ScanMode.ScanAll }, null, TestContext.Current.CancellationToken);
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
        Assert.Equal((ScanMode.ScanPaths, 1, 1), (second.Request.Mode, second.FilesScanned, second.ItemsAdded));
        Assert.Empty(host.Errors);
    }

    // The rule of a plugin can throw anything, for example because something it asks does not respond.
    [Theory]
    [InlineData("B (2000).mkv", false)]
    [InlineData("B (2000).mkv", true)]
    [InlineData("B (2000)", false)]
    [InlineData("B (2000)", true)]
    public async Task BrokenIgnoreRule_HoldsUpNoOtherFile(string brokenName, bool isTimeout)
    {
        var isBroken = true;
        var rule = new Mock<IScanIgnoreRule>();
        rule.Setup(r => r.Name).Returns("Plugin");
        rule.Setup(r => r.ShouldIgnore(It.IsAny<FileSystemMetadata>(), It.IsAny<ScanContext>())).Returns((FileSystemMetadata f, ScanContext _) =>
            isBroken && f.Name == brokenName ? throw (isTimeout ? new TaskCanceledException("Broken") : new InvalidOperationException("Broken")) : false);
        await using var host = await CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, "C (2000)/C (2000).mkv"), rule: rule.Object);
        await ReportAsync(A, B);
        host.GetItem<Movie>(A);
        Assert.DoesNotContain(host.GetItems(), i => i.Path == host.GetPath(B));
        Assert.Contains(host.Errors, e => e.Contains("Broken", StringComparison.Ordinal));

        isBroken = false;
        await ReportAsync(B);
        host.GetItem<Movie>(B);

        async Task ReportAsync(params string[] files)
        {
            var ended = new TaskCompletionSource<ScanResult>();
            host.Scanner.ScanCompleted += OnScanCompleted;
            foreach (var file in files)
            {
                host.AddFile(file);
                host.GetService<LibraryMonitor>().ReportFileSystemChanged(host.GetPath(file));
            }

            _clock.Advance(TimeSpan.FromMinutes(2));
            var result = await ended.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            host.Scanner.ScanCompleted -= OnScanCompleted;
            Assert.Equal((ScanStatus.Completed, null), (result.Status, result.Error));

            void OnScanCompleted(object? sender, ScanCompletedEventArgs e) => ended.TrySetResult(e.Result);
        }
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
    public void Start_WhileItRuns_DoesNotListenTwice()
    {
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(m => m.RootFolder).Returns(new AggregateFolder { Children = [] });
        var monitor = new LibraryMonitor(
            NullLogger<LibraryMonitor>.Instance,
            libraryManager.Object,
            new InMemoryFileSystem(),
            Mock.Of<IDirectoryService>(),
            Mock.Of<IHostApplicationLifetime>(),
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

    [Fact]
    public async Task RealtimeMonitor_SwitchedInLibraryOptions_IsAppliedWhileRunning()
    {
        // The library is in memory only, so the monitor logs that it cannot watch it instead of watching it.
        var logger = new WatchAttemptLogger();
        await using var host = await CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, A), logger: logger);
        var monitor = host.GetService<LibraryMonitor>();
        var library = Assert.IsType<CollectionFolder>(host.LibraryManager.GetItemById(host.LibraryId));
        var options = library.GetLibraryOptions();
        Assert.False(options.EnableRealtimeMonitor);
        monitor.Start();
        Assert.Empty(logger.Paths);

        options.EnableRealtimeMonitor = true;
        library.UpdateLibraryOptions(options);
        Assert.Equal([Path.TrimEndingDirectorySeparator(host.GetPath(string.Empty))], logger.Paths);

        options.EnableRealtimeMonitor = false;
        library.UpdateLibraryOptions(options);
        Assert.Single(logger.Paths);

        monitor.Stop();
        options.EnableRealtimeMonitor = true;
        library.UpdateLibraryOptions(options);
        Assert.Single(logger.Paths);
        Assert.Empty(host.Errors);
    }

    private Task<PersistenceHost> CreateAsync(FixtureLibrary library, IFileChangeQueue? queue = null, ILogger<LibraryMonitor>? logger = null, IScanIgnoreRule? rule = null)
        => PersistenceHost.CreateAsync(library, services =>
        {
            services.AddSingleton<TimeProvider>(_clock);
            services.AddSingleton<LibraryMonitor>();
            if (queue is not null)
            {
                services.AddSingleton(queue);
            }

            if (logger is not null)
            {
                services.AddSingleton(logger);
            }

            if (rule is not null)
            {
                services.AddSingleton(rule);
            }
        });

    /// <summary>
    /// Collects the paths the monitor tried to watch.
    /// </summary>
    private sealed class WatchAttemptLogger : ILogger<LibraryMonitor>
    {
        private const string Prefix = "Skipping realtime monitor for ";

        private readonly ConcurrentQueue<string> _paths = new();

        public string[] Paths => [.. _paths];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);
            if (message.StartsWith(Prefix, StringComparison.Ordinal))
            {
                _paths.Enqueue(message[Prefix.Length..message.IndexOf(" because ", StringComparison.Ordinal)]);
            }
        }
    }
}
