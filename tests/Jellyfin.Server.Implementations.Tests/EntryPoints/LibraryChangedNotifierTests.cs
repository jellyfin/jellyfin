using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.EntryPoints;
using Emby.Server.Implementations.Playlists;
using Jellyfin.Data.Events;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.EntryPoints;

public class LibraryChangedNotifierTests
{
    // How long a test waits for the notifier's timer callback to run. Generous: the assertions are
    // about a batch being sent at all, not about how promptly.
    private static readonly TimeSpan _flushTimeout = TimeSpan.FromSeconds(15);

    private readonly Mock<ILibraryManager> _libraryManager = new();
    private readonly Mock<IServerConfigurationManager> _configurationManager = new();
    private readonly Mock<ISessionManager> _sessionManager = new();
    private readonly Mock<IUserManager> _userManager = new();
    private readonly Mock<IProviderManager> _providerManager = new();
    private readonly Mock<ILibraryScanner> _libraryScanner = new();
    private readonly ServerConfiguration _configuration = new();

    private int _flushCount;

    public LibraryChangedNotifierTests()
    {
        _configurationManager.SetupGet(e => e.Configuration).Returns(_configuration);

        // Reading the session list is the first thing a flush does, so it stands in for "a batch was
        // sent" without having to mock a whole user library behind it.
        _sessionManager.SetupGet(e => e.Sessions)
            .Returns(() =>
            {
                Interlocked.Increment(ref _flushCount);
                return [];
            });
    }

    [Fact]
    public async Task OnLibraryItemUpdated_BatchSizeCapReached_SendsWithoutWaitingForWindow()
    {
        // Long enough that only the size cap can close the batch.
        _configuration.LibraryUpdateDuration = 3600;

        var notifier = CreateNotifier();
        await notifier.StartAsync(TestContext.Current.CancellationToken);

        for (var i = 0; i < LibraryChangedNotifier.MaxBatchSize; i++)
        {
            RaiseItemUpdated();
        }

        Assert.True(await WaitForFlushAsync(1), "The batch was not sent once it hit the size cap.");

        await notifier.StopAsync(TestContext.Current.CancellationToken);
        notifier.Dispose();
    }

    [Fact]
    public async Task OnLibraryItemUpdated_ChangesNeverPause_StillSendsOnTheWindow()
    {
        // A scan changes items continuously. The window must run from the first change of a batch, or
        // the batch never closes and holds every item it named alive for the length of the scan.
        _configuration.LibraryUpdateDuration = 1;

        var notifier = CreateNotifier();
        await notifier.StartAsync(TestContext.Current.CancellationToken);

        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < _flushTimeout && Volatile.Read(ref _flushCount) == 0)
        {
            // Well below the window, and well below the size cap over the whole loop.
            RaiseItemUpdated();
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        Assert.True(Volatile.Read(ref _flushCount) > 0, "The batch was never sent while changes kept arriving.");

        await notifier.StopAsync(TestContext.Current.CancellationToken);
        notifier.Dispose();
    }

    [Fact]
    public async Task RefreshProgress_HasDetailsOfTheScan_AndIsThrottled()
    {
        // Counts as the folder of a library without looking for its parent.
        var folder = new PlaylistsFolder { Id = Guid.NewGuid() };
        var library = new CollectionFolder { Id = Guid.NewGuid() };
        var progress = new ScanProgress { CorrelationId = Guid.NewGuid(), FilesFound = 12, Identified = 3 };
        _libraryManager.Setup(m => m.GetCollectionFolders(folder)).Returns([library]);
        IReadOnlyList<ActiveScan> scans = [new ActiveScan { Request = new ScanRequest(), LibraryIds = [library.Id], ItemIds = [], StartedUtc = DateTime.UtcNow, Progress = progress }];
        _libraryScanner.Setup(s => s.GetScans()).Returns([]);
        var messages = new List<Dictionary<string, string>>();
        _sessionManager.Setup(s => s.SendMessageToAdminSessions(SessionMessageType.RefreshProgress, It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>()))
            .Callback((SessionMessageType _, Dictionary<string, string> m, CancellationToken _) => messages.Add(m))
            .Returns(Task.CompletedTask);
        using var notifier = CreateNotifier();
        await notifier.StartAsync(TestContext.Current.CancellationToken);

        // Without a scan there is only what was always there.
        _providerManager.Raise(p => p.RefreshStarted += null, _providerManager.Object, new GenericEventArgs<BaseItem>(folder));
        Assert.Equal([folder.Id.ToString("N"), library.Id.ToString("N")], messages.ConvertAll(m => m["ItemId"]));
        Assert.All(messages, m => Assert.Equal(["ItemId", "Progress"], m.Keys));

        // Too soon after the last one, also while the percentage is still 0.
        messages.Clear();
        _libraryScanner.Setup(s => s.GetScans()).Returns(scans);
        _providerManager.Raise(p => p.RefreshProgress += null, _providerManager.Object, new GenericEventArgs<Tuple<BaseItem, double>>(new(folder, 0)));
        Assert.Empty(messages);

        _providerManager.Raise(p => p.RefreshCompleted += null, _providerManager.Object, new GenericEventArgs<BaseItem>(folder));
        Assert.Equal(2, messages.Count);
        Assert.All(messages, m => Assert.Equal(
            (progress.CorrelationId.ToString("N"), "FileScan", "12", "3", "0", "0", "0"),
            (m["ScanId"], m["Stage"], m["DetectedCount"], m["IdentifiedCount"], m["EnrichedCount"], m["PersistedCount"], m["DispatchedCount"])));
    }

    private LibraryChangedNotifier CreateNotifier()
        => new(
            _libraryManager.Object,
            _configurationManager.Object,
            _sessionManager.Object,
            _userManager.Object,
            NullLogger<LibraryChangedNotifier>.Instance,
            _providerManager.Object,
            _libraryScanner.Object);

    // A folder passes the notifier's item filter without needing any of BaseItem's static services.
    private void RaiseItemUpdated()
        => _libraryManager.Raise(
            e => e.ItemUpdated += null,
            _libraryManager.Object,
            new ItemChangeEventArgs { Item = new Folder { Id = Guid.NewGuid() } });

    private async Task<bool> WaitForFlushAsync(int expected)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < _flushTimeout)
        {
            if (Volatile.Read(ref _flushCount) >= expected)
            {
                return true;
            }

            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        return false;
    }
}
