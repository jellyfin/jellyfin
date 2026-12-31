using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Orchestration.Pipeline;
using Jellyfin.Scanner.Persistence.Planning;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// What only shows with more than one subtree. How the fixtures are stored is checked in <see cref="FullScanTests"/>.
/// </summary>
[Collection(ServerHostTests.Name)]
public class ScanPipelineTests
{
    // A series with its season is 100 items and fills a transaction on its own. Episode 99 is left free for moves.
    private const int EpisodesPerSeries = 98;

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task CancelledScan_LeavesOnlyCompleteSubtrees(int cancelAfter)
    {
        var library = CreateShows(6);
        await using var host = await PersistenceHost.CreateAsync(library);
        using var cancellation = new CancellationTokenSource();
        host.Plans.Executed = _ =>
        {
            if (host.Plans.Results.Count == cancelAfter)
            {
                cancellation.Cancel();
            }
        };

        var result = await host.Scanner.RunAsync(new ScanRequest(), null, cancellation.Token);

        Assert.Equal((ScanStatus.Cancelled, null), (result.Status, result.Error));
        Assert.False(host.Scanner.IsScanRunning);
        var items = host.GetItems();
        Assert.Equal(cancelAfter, items.OfType<Series>().Count());
        Assert.Equal(cancelAfter * (EpisodesPerSeries + 2), items.Count);
        Assert.Equal(items.Count, result.ItemsAdded);
        Assert.Empty(host.Errors);

        // The next scan does the rest.
        host.Plans.Executed = null;
        await host.ScanAsync();
        Assert.Equal(6 * (EpisodesPerSeries + 2), host.GetItems().Count);
        Assert.Equal((6 - cancelAfter) * (EpisodesPerSeries + 2), host.LastScan!.ItemsAdded);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(40)]
    [InlineData(100)]
    public async Task ScanCancelledInTheMiddleOfStage3_LeavesOnlyCompleteSubtrees(int cancelAfter)
    {
        using var cancellation = new CancellationTokenSource();
        var enriched = 0;
        var library = CreateShows(4, _ =>
        {
            if (Interlocked.Increment(ref enriched) == cancelAfter)
            {
                cancellation.Cancel();
            }
        });
        await using var host = await PersistenceHost.CreateAsync(library);

        var result = await host.Scanner.RunAsync(new ScanRequest(), null, cancellation.Token);

        Assert.Equal(ScanStatus.Cancelled, result.Status);
        var items = host.GetItems();
        Assert.Equal(items.OfType<Series>().Count() * (EpisodesPerSeries + 2), items.Count);
        Assert.True(items.OfType<Series>().Count() < 4);
        Assert.Empty(host.Errors);
    }

    [Fact]
    public async Task EpisodesOfOneSeries_AreWrittenTogether()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateShows(3));
        await host.ScanAsync();

        var plans = host.Plans.Results.Take(host.Plans.EndOfItems!.Value).Select(r => r.Plan).ToList();
        Assert.Equal(3, plans.Count);
        Assert.Equal(["Show 1", "Show 2", "Show 3"], plans.Select(p => p.SubtreeRoot!.Name));
        Assert.All(plans, p => Assert.Equal(EpisodesPerSeries + 2, p.Operations.Count));
    }

    [Fact]
    public async Task ManySmallSubtrees_AreWrittenInBatches()
    {
        var files = Enumerable.Range(1, 250).Select(i => $"Movie {i:000} (2000)/Movie {i:000} (2000).mkv");
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, string.Join('\n', files)));
        await host.ScanAsync();

        Assert.Equal([100, 100, 50], host.Plans.Results.Take(host.Plans.EndOfItems!.Value).Select(r => r.Inserted.Count));
    }

    [Fact]
    public async Task Extras_AreWrittenTogetherWithTheirOwner()
    {
        var files = Enumerable.Range(1, 70).SelectMany(i => new[] { $"Movie {i:00} (2000)/Movie {i:00} (2000).mkv", $"Movie {i:00} (2000)/trailers/One.mkv", $"Movie {i:00} (2000)/trailers/Two.mkv" });
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, string.Join('\n', files)));
        await host.ScanAsync();

        var plans = host.Plans.Results.Take(host.Plans.EndOfItems!.Value).Select(r => r.Inserted.ToHashSet()).ToList();
        Assert.Equal([102, 102, 6], plans.Select(p => p.Count));
        Assert.All(host.GetItems().OfType<Trailer>(), t => Assert.Contains(plans, p => p.Contains(t.Id) && p.Contains(t.OwnerId)));
    }

    /// <summary>
    /// Every item can be an owner, so the links between extras and owners have to go before the next library.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task StoredLibrary_LeavesNoOwnersOfExtrasInMemory()
    {
        const string Owner = "Movie (2000)/Movie (2000).mkv";
        var interceptor = new Mock<IEnrichmentInterceptor>();
        await using var host = await PersistenceHost.CreateAsync(
            new FixtureLibrary("Movies", CollectionType.movies, Owner + "\nMovie (2000)/trailers/One.mkv"),
            s => s.AddSingleton(interceptor.Object));
        var owners = host.GetService<ExtraOwners>();
        ScanContext? used = null;
        interceptor.Setup(i => i.InterceptAsync(It.IsAny<EnrichedItem>(), It.IsAny<ScanContext>(), It.IsAny<EnrichmentOptions>(), It.IsAny<CancellationToken>()))
            .Returns((EnrichedItem item, ScanContext context, EnrichmentOptions _, CancellationToken _) =>
            {
                Assert.NotEmpty(owners.GetSharedItems(host.GetPath(Owner), context));
                used = context;
                return ValueTask.FromResult(item);
            });

        await host.ScanAsync();

        Assert.Empty(owners.GetSharedItems(host.GetPath(Owner), used!));
        Assert.Equal(host.GetItem<Movie>(Owner).Id, host.GetItem<Trailer>("Movie (2000)/trailers/One.mkv").OwnerId);
    }

    [Fact]
    public async Task FileMovedIntoAnotherSubtree_KeepsItsItem()
    {
        await using var host = await CreateWithSizesAsync(3);
        await host.ScanAsync();
        var episode = host.GetItem<Episode>("Show 3/Season 1/Show 3 S01E05.mkv");
        await host.SetPlayedAsync(episode);

        // The old place belongs to a later subtree than the new one, and the other way round.
        host.Move("Show 3/Season 1/Show 3 S01E05.mkv", "Show 1/Season 1/Show 1 S01E99.mkv");
        host.Move("Show 1/Season 1/Show 1 S01E01.mkv", "Show 2/Season 1/Show 2 S01E99.mkv");
        host.Remove("Show 2/Season 1/Show 2 S01E01.mkv");
        await host.ScanAsync();

        Assert.Equal((2, 1), (host.LastScan!.ItemsMoved, host.LastScan.ItemsRemoved));
        Assert.Equal(0, host.LastScan.ItemsAdded);
        var moved = host.GetItem<Episode>("Show 1/Season 1/Show 1 S01E99.mkv");
        Assert.Equal((episode.Id, "Show 1", 99), (moved.Id, moved.SeriesName, moved.IndexNumber));
        Assert.True(host.IsPlayed(moved));
    }

    [Fact]
    public async Task SubtreeThatCannotBeStored_DoesNotStopTheScan_AndKeepsWhatWasMoved()
    {
        await using var host = await CreateWithSizesAsync(3);
        await host.ScanAsync();
        var episode = host.GetItem<Episode>("Show 3/Season 1/Show 3 S01E05.mkv");
        host.Move("Show 3/Season 1/Show 3 S01E05.mkv", "Show 1/Season 1/Show 1 S01E99.mkv");
        host.Remove("Show 3/Season 1/Show 3 S01E06.mkv");
        host.AddFile("Show 2/Season 1/Show 2 S01E99.mkv", 55555);
        await using (var context = host.CreateDbContext())
        {
            await context.Database.ExecuteSqlRawAsync("CREATE TRIGGER Fail BEFORE UPDATE ON BaseItems WHEN NEW.Path LIKE '%Show 1 S01E99%' BEGIN SELECT RAISE(ABORT, 'Broken'); END", TestContext.Current.CancellationToken);
        }

        var result = await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);
        Assert.Equal(ScanStatus.Completed, result.Status);

        // First together with the others, and then alone.
        Assert.Equal(2, host.Errors.Count);
        Assert.Equal((1, 1), (result.ItemsAdded, result.ItemsRemoved));
        Assert.Contains(host.GetItems(), i => i.Id.Equals(episode.Id));

        await using (var context = host.CreateDbContext())
        {
            await context.Database.ExecuteSqlRawAsync("DROP TRIGGER Fail", TestContext.Current.CancellationToken);
        }

        await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);
        Assert.Equal(episode.Id, host.GetItem<Episode>("Show 1/Season 1/Show 1 S01E99.mkv").Id);
    }

    [Fact]
    public async Task SubtreeThatCannotBePlanned_DoesNotStopTheScan_AndKeepsWhatWasMoved()
    {
        var planner = new BreakablePlanner("Show 1 S01E99");
        await using var host = await CreateWithSizesAsync(3, s => s.AddSingleton<IPersistencePlanner>(p => planner.Wrap(ActivatorUtilities.CreateInstance<PersistencePlanner>(p))));
        await host.ScanAsync();
        var episode = host.GetItem<Episode>("Show 3/Season 1/Show 3 S01E05.mkv");
        await host.SetPlayedAsync(episode);
        host.Move("Show 3/Season 1/Show 3 S01E05.mkv", "Show 1/Season 1/Show 1 S01E99.mkv");
        host.Remove("Show 3/Season 1/Show 3 S01E06.mkv");
        host.AddFile("Show 2/Season 1/Show 2 S01E99.mkv", 55555);
        planner.IsBroken = true;

        var result = await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);
        Assert.Equal(ScanStatus.Completed, result.Status);

        Assert.NotEmpty(host.Errors);
        Assert.Equal((1, 1), (result.ItemsAdded, result.ItemsRemoved));
        Assert.Contains(host.GetItems(), i => i.Id.Equals(episode.Id));

        planner.IsBroken = false;
        await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);
        var moved = host.GetItem<Episode>("Show 1/Season 1/Show 1 S01E99.mkv");
        Assert.Equal(episode.Id, moved.Id);
        Assert.True(host.IsPlayed(moved));
    }

    // A moved file that is found by its provider IDs alone, because its size changed, is kept as well as one found by its size.
    [Theory]
    [InlineData(99999)]
    [InlineData(1000)]
    public async Task MovieThatCannotBePlanned_KeepsWhatWasMoved(long newSize)
    {
        const string OldPath = "Alien (1979)/Alien (1979).mkv";
        const string NewPath = "Alien (1979) 4K/Alien Remastered.mkv";
        var library = new FixtureLibrary("Movies", CollectionType.movies, OldPath + "\nZulu (1964)/Zulu (1964).mkv");
        library.SetMetadata(OldPath, i => i.SetProviderId(MetadataProvider.Tmdb, "348"));
        library.SetMetadata(NewPath, i => i.SetProviderId(MetadataProvider.Tmdb, "348"));
        var planner = new BreakablePlanner("Alien Remastered");
        await using var host = await PersistenceHost.CreateAsync(library, s => s.AddSingleton<IPersistencePlanner>(p => planner.Wrap(ActivatorUtilities.CreateInstance<PersistencePlanner>(p))));
        host.AddFile(OldPath, 1000);
        host.AddFile("Zulu (1964)/Zulu (1964).mkv", 2000);
        await host.ScanAsync();
        var movie = host.GetItem<Movie>(OldPath);
        await host.SetPlayedAsync(movie);

        host.Remove("Alien (1979)");
        host.AddFile(NewPath, newSize);
        planner.IsBroken = true;
        var result = await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);

        Assert.NotEmpty(host.Errors);
        Assert.Equal(0, result.ItemsRemoved);
        Assert.Contains(host.GetItems(), i => i.Id.Equals(movie.Id));

        planner.IsBroken = false;
        await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);
        var moved = host.GetItem<Movie>(NewPath);
        Assert.Equal(movie.Id, moved.Id);
        Assert.True(host.IsPlayed(moved));
    }

    [Fact]
    public async Task MovieThatCannotBePlanned_KeepsWhatWasMovedToItAsVersion()
    {
        const string Primary = "Alien (1979)/Alien (1979) - 1080p.mkv";
        const string Version = "Alien (1979)/Alien (1979) - 720p.mkv";
        const string OldPath = "Nostromo (1979)/Nostromo (1979).mkv";
        const string Unrelated = "Zulu (1964)/Zulu (1964).mkv";
        var planner = new BreakablePlanner("Alien (1979) - 1080p");
        await using var host = await PersistenceHost.CreateAsync(
            new FixtureLibrary("Movies", CollectionType.movies, string.Join('\n', Primary, OldPath, Unrelated)),
            s => s.AddSingleton<IPersistencePlanner>(p => planner.Wrap(ActivatorUtilities.CreateInstance<PersistencePlanner>(p))));
        host.AddFile(Primary, 1000);
        host.AddFile(OldPath, 2000);
        host.AddFile(Unrelated, 3000);
        await host.ScanAsync();
        var movie = host.GetItem<Movie>(OldPath);
        await host.SetPlayedAsync(movie);

        host.Move(OldPath, Version);
        host.Remove(Unrelated);
        planner.IsBroken = true;
        var result = await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);

        Assert.NotEmpty(host.Errors);
        Assert.Equal(1, result.ItemsRemoved);
        Assert.Contains(host.GetItems(), i => i.Id.Equals(movie.Id));

        planner.IsBroken = false;
        await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);
        var moved = host.GetItem<Movie>(Version);
        Assert.Equal((movie.Id, host.GetItem<Movie>(Primary).Id), (moved.Id, moved.PrimaryVersionId));
        Assert.True(host.IsPlayed(moved));
    }

    [Fact]
    public async Task NewVersionAndNewExtra_JoinAnUnchangedMovie()
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, "A (2000)/A (2000) - 1080p.mkv\nB (2000)/B (2000).mkv"));
        await host.ScanAsync();
        var movie = host.GetItem<Movie>("A (2000)/A (2000) - 1080p.mkv");

        host.AddFile("A (2000)/A (2000) - 720p.mkv");
        host.AddFile("B (2000)/trailers/Teaser.mkv");
        await host.ScanAsync();

        var version = host.GetItem<Movie>("A (2000)/A (2000) - 720p.mkv");
        Assert.Equal(movie.Id, version.PrimaryVersionId);
        Assert.Equal(host.GetItem<Movie>("B (2000)/B (2000).mkv").Id, host.GetItem<Trailer>("B (2000)/trailers/Teaser.mkv").OwnerId);
        Assert.Equal(2, host.LastScan!.ItemsAdded);

        Assert.True((await host.ScanAsync())[0].Plan.IsEmpty);
    }

    [Fact]
    public async Task Progress_ReachesTheListenersWithTheIdOfTheScan()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateShows(2));
        var progress = new ConcurrentQueue<ScanProgress>();
        var completed = new ConcurrentQueue<ScanResult>();
        host.Scanner.ProgressChanged += (_, e) => progress.Enqueue(e.Progress);
        host.Scanner.ScanCompleted += (_, e) => completed.Enqueue(e.Result);

        var request = new ScanRequest();
        await host.ScanAsync(request);

        Assert.All(progress, p => Assert.Equal(request.CorrelationId, p.CorrelationId));
        var last = progress.Last();
        var items = 2 * (EpisodesPerSeries + 2);
        Assert.Equal((100, 2 * EpisodesPerSeries, 2 * EpisodesPerSeries, items, items), (last.Percent, last.FilesFound, last.Identified, last.Enriched, last.Persisted));
        Assert.True(last.QueuedForPostProcessing >= 2 * EpisodesPerSeries);
        Assert.Same(host.LastScan, Assert.Single(completed));
        Assert.Equal(2 * EpisodesPerSeries, host.LastScan!.FilesScanned);
    }

    [Fact]
    public async Task EndOfScan_RunsForWalksOnly()
    {
        var statistics = new Mock<IJellyfinDatabaseProvider>();
        await using var host = await PersistenceHost.CreateAsync(CreateShows(1), s => s.AddSingleton<IScanAggregator>(new DatabaseStatisticsAggregator(statistics.Object)));
        var updates = 0;
        host.GetService<ScanLibraries>().UpdateLibraryFolders = _ =>
        {
            updates++;
            return Task.CompletedTask;
        };

        await host.ScanAsync();
        await host.ScanAsync(ScanMode.ScanAll);
        Assert.Equal((2, 2), (statistics.Invocations.Count, updates));

        await host.ScanAsync(new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [host.GetPath("Show 1")] });
        Assert.NotNull(host.Plans.EndOfItems);
        await host.ScanAsync(new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [host.GetItem<Series>("Show 1").Id] });
        Assert.Null(host.Plans.EndOfItems);
        Assert.Equal((2, 2), (statistics.Invocations.Count, updates));
    }

    [Fact]
    public async Task BrokenSource_FailsTheScanAndTheNextOneRuns()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateShows(1));
        var libraries = host.GetService<ScanLibraries>();
        libraries.UpdateLibraryFolders = _ => throw new InvalidOperationException("Broken");
        var result = await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);
        Assert.Equal((ScanStatus.Failed, "Broken"), (result.Status, result.Error?.Message));

        libraries.UpdateLibraryFolders = _ => Task.CompletedTask;
        result = await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);
        Assert.Equal((ScanStatus.Completed, EpisodesPerSeries + 2), (result.Status, result.ItemsAdded));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LibraryMonitor_StopsOnlyIfConfigured(bool isKeptRunning)
    {
        var monitor = new Mock<ILibraryMonitor>();
        await using var host = await PersistenceHost.CreateAsync(CreateShows(1), s => s.AddSingleton(new Lazy<ILibraryMonitor>(monitor.Object)));
        host.ScannerOptions.KeepLibraryMonitorRunning = isKeptRunning;
        await host.ScanAsync();

        Assert.Equal(isKeptRunning ? [] : ["Stop", "Start"], monitor.Invocations.Select(i => i.Method.Name));
    }

    [Fact]
    public async Task Database_IsToldWhileScansRun()
    {
        var database = new Mock<IJellyfinDatabaseProvider>();
        await using var host = await PersistenceHost.CreateAsync(CreateShows(1), s => s.AddSingleton(database.Object));
        database.Invocations.Clear();
        await host.ScanAsync();

        Assert.Equal(
            [nameof(IJellyfinDatabaseProvider.BeginBulkWrites), nameof(IJellyfinDatabaseProvider.EndBulkWritesAsync)],
            database.Invocations.Where(i => i.Method.Name.Contains("BulkWrites", StringComparison.Ordinal)).Select(i => i.Method.Name));
    }

    // So that a moved file cannot be mistaken for another one.
    private static async Task<PersistenceHost> CreateWithSizesAsync(int count, Action<IServiceCollection>? configure = null)
    {
        var library = CreateShows(count);
        var host = await PersistenceHost.CreateAsync(library, configure);
        for (var i = 0; i < library.Files.Count; i++)
        {
            host.AddFile(library.Files[i], 1000 + i);
        }

        return host;
    }

    private static FixtureLibrary CreateShows(int count, Action<BaseItem>? onMetadata = null)
    {
        var files = Enumerable.Range(1, count)
            .SelectMany(s => Enumerable.Range(1, EpisodesPerSeries).Select(e => string.Create(CultureInfo.InvariantCulture, $"Show {s}/Season 1/Show {s} S01E{e:00}.mkv")))
            .ToList();
        var library = new FixtureLibrary("Shows", CollectionType.tvshows, string.Join('\n', files));
        if (onMetadata is not null)
        {
            files.ForEach(f => library.SetMetadata(f, onMetadata));
        }

        return library;
    }

    // Fails to plan every subtree with a file whose name contains the text, while it is broken.
    private sealed class BreakablePlanner(string fileName)
    {
        public string FileName { get; } = fileName;

        public bool IsBroken { get; set; }

        public IPersistencePlanner Wrap(IPersistencePlanner planner) => new Planner(this, planner);

        private sealed class Planner(BreakablePlanner owner, IPersistencePlanner inner) : IPersistencePlanner
        {
            public ValueTask<PersistencePlan> CreatePlanAsync(PersistenceInput input, ScanRequest request, CancellationToken cancellationToken)
                => owner.IsBroken && input.Items.Any(i => Path.GetFileName(i.Item.Path)?.Contains(owner.FileName, StringComparison.Ordinal) == true)
                    ? throw new InvalidOperationException("Broken")
                    : inner.CreatePlanAsync(input, request, cancellationToken);
        }
    }
}
