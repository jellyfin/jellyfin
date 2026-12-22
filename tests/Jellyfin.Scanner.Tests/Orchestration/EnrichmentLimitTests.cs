using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Orchestration.Pipeline;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Enrichment;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// How many items get metadata at once is a setting of the server, however many scans are running.
/// </summary>
[Collection(ServerHostTests.Name)]
public class EnrichmentLimitTests
{
    private static readonly string _views = Path.Combine(FixtureLibrary.MemoryRoot, "config", "root", "default");
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ScansAtTheSameTime_ShareTheLimit(int limit)
    {
        var (running, max) = (0, 0);
        var slow = new FakeCustomProvider<Movie>("Slow", _ =>
        {
            var now = Interlocked.Increment(ref running);
            for (var current = Volatile.Read(ref max); current < now; current = Volatile.Read(ref max))
            {
                Interlocked.CompareExchange(ref max, now, current);
            }

            Thread.Sleep(50);
            Interlocked.Decrement(ref running);
            return ItemUpdateType.None;
        });
        await using var host = await PersistenceHost.CreateAsync(
            new FixtureLibrary("First", CollectionType.movies, string.Join('\n', GetFilms())),
            s => s.AddSingleton<IMetadataProvider>(slow));
        host.ScannerOptions.EnrichmentMaxDegreeOfParallelism = limit;
        foreach (var name in new[] { "Second", "Third" })
        {
            var path = Path.Combine(FixtureLibrary.MemoryRoot, "media", name);
            foreach (var film in GetFilms())
            {
                host.FileSystem.AddFile(Path.Combine(path, film));
            }

            host.FileSystem.AddShortcut(Path.Combine(_views, name, name + ".mblink"), path);
            host.FileSystem.AddFile(Path.Combine(_views, name, "movies.collection"));
        }

        await host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);
        var libraries = host.LibraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().ToList();

        var results = await Task.WhenAll(libraries.Select(l => host.Scanner.QueueScan(new ScanRequest { LibraryIds = [l.Id] }))).WaitAsync(_timeout, TestContext.Current.CancellationToken);

        Assert.Equal(3, libraries.Count);
        Assert.All(results, r => Assert.Equal((ScanStatus.Completed, 4), (r.Status, r.ItemsAdded)));
        Assert.Equal(limit, max);
    }

    /// <summary>
    /// The refresh of a single movie takes turns with a scan that has many items waiting.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task SmallScan_DoesNotWaitForALargeOne()
    {
        const int Max = 2;
        var cancellationToken = TestContext.Current.CancellationToken;
        using var slots = new SemaphoreSlim(Max, Max);
        using var large = new EnrichmentLimit(slots, Max);
        using var small = new EnrichmentLimit(slots, Max);
        var order = new ConcurrentQueue<string>();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var items = Enumerable.Range(0, 50).Select(_ => RunAsync(large, "large")).ToList();
        items.Add(RunAsync(small, "small"));
        start.SetResult();
        await Task.WhenAll(items).WaitAsync(_timeout, cancellationToken);

        // Those that were running, and those that were waiting for the next free slot.
        Assert.InRange(order.ToList().IndexOf("small"), 0, 2 * Max);

        Task<bool> RunAsync(EnrichmentLimit limit, string scan)
            => limit.RunAsync(
                async () =>
                {
                    await start.Task;
                    order.Enqueue(scan);
                    return true;
                },
                cancellationToken);
    }

    [Fact]
    public async Task FailedOrCancelledItem_FreesItsSlot()
    {
        using var slots = new SemaphoreSlim(1, 1);
        using var limit = new EnrichmentLimit(slots, 1);
        using var cancellation = new CancellationTokenSource();
        var blocker = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        await Assert.ThrowsAsync<InvalidOperationException>(() => limit.RunAsync<bool>(() => throw new InvalidOperationException(), CancellationToken.None));
        var running = limit.RunAsync(() => blocker.Task, CancellationToken.None);
        var waiting = limit.RunAsync(() => Task.FromResult(true), cancellation.Token);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        blocker.SetResult(true);
        Assert.True(await running);

        Assert.True(await limit.RunAsync(() => Task.FromResult(true), CancellationToken.None).WaitAsync(_timeout, TestContext.Current.CancellationToken));
        Assert.Equal(1, slots.CurrentCount);
    }

    private static IEnumerable<string> GetFilms() => Enumerable.Range(0, 4).Select(i => $"{(char)('A' + i)} (2000)/{(char)('A' + i)} (2000).mkv");
}
