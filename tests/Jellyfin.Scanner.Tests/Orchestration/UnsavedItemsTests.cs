using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// The rest of the server only sees what is saved, also while a scan is running and after one that did not get to the end. The scan itself
/// needs the others: an episode is looked up with the IDs of its series, which is stored together with it.
/// </summary>
[Collection(ServerHostTests.Name)]
public class UnsavedItemsTests
{
    private const string Song = "Artist/Album/1.mp3";
    private const string Episode = "Show/Season 1/Show S01E01.mkv";

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData(CollectionType.music, Song, "Artist/Album/2.mp3 | Artist/Second/1.mp3")]
    [InlineData(CollectionType.music, Song, "Other/Album/1.mp3")]
    [InlineData(CollectionType.tvshows, Episode, "Show/Season 2/Show S02E01.mkv | Other/Season 1/Other S01E01.mkv")]
    [InlineData(CollectionType.movies, "A/A.mkv", "B/B.mkv | B/trailers/Teaser.mkv | C [boxset]/D/D.mkv")]
    public async Task CancelledScan_LeavesNothingUnsavedInTheCache(CollectionType type, string stored, string added)
    {
        var watcher = new Watcher();
        await using var host = await CreateAsync(type, watcher, stored);
        var files = added.Split(" | ");
        Array.ForEach(files, f => host.AddFile(f, 4321));

        // Everything is through Stage 3 by then, and nothing is written.
        using var cancellation = new CancellationTokenSource();
        watcher.BeforeWrite = _ => cancellation.Cancel();
        var result = await host.Scanner.RunAsync(new ScanRequest(), null, cancellation.Token);

        Assert.Equal(ScanStatus.Cancelled, result.Status);
        var storedIds = host.GetItems().Select(i => i.Id).ToHashSet();
        var unsaved = watcher.Items.Where(i => !storedIds.Contains(i.Id)).ToList();
        Assert.NotEmpty(unsaved);
        Assert.Contains(unsaved, i => i.IsFolder || i is Video);
        Assert.All(unsaved, i => Assert.Null(host.LibraryManager.GetItemById(i.Id)));
        Assert.All(
            host.GetItems().Select(i => host.LibraryManager.GetItemById(i.Id)).OfType<Folder>().SelectMany(f => f.Children),
            c => Assert.Contains(c.Id, storedIds));
    }

    // Whoever edits an album in the web client saves its songs as well.
    [Fact]
    public async Task EditAfterACancelledScan_SavesNoSongThatTheScanFound()
    {
        var watcher = new Watcher();
        await using var host = await CreateAsync(CollectionType.music, watcher, Song);
        host.AddFile("Artist/Album/2.mp3", 4321);
        using var cancellation = new CancellationTokenSource();
        watcher.BeforeWrite = _ => cancellation.Cancel();
        await host.Scanner.RunAsync(new ScanRequest(), null, cancellation.Token);

        var album = (MusicAlbum)host.LibraryManager.GetItemById(host.GetItem<MusicAlbum>("Artist/Album").Id)!;
        foreach (var song in album.Children)
        {
            await song.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, TestContext.Current.CancellationToken);
        }

        Assert.Equal([host.GetPath(Song)], host.GetItems().OfType<Audio>().Select(s => s.Path));

        // The next scan finds it as a new file.
        watcher.BeforeWrite = null;
        await host.ScanAsync();
        Assert.Equal([host.GetPath("Artist/Album/2.mp3")], host.Plans.Results.SelectMany(r => r.Plan.Operations).Where(o => o is { Kind: PersistenceOperationKind.Insert, Item: Audio }).Select(o => o.Item!.Path));
    }

    [Fact]
    public async Task RunningScan_KeepsItsItemsToItself()
    {
        const string NewEpisode = "Other/Season 1/Other S01E01.mkv";
        var watcher = new Watcher();
        await using var host = await CreateAsync(CollectionType.tvshows, watcher, Episode);
        var series = host.GetItem<Series>("Show");
        host.Library.SetMetadata("Show", i => i.Name = "New name");
        host.FileSystem.AddFile(host.GetPath("Show/tvshow.nfo"), 100, DateTime.UtcNow.AddMinutes(1));
        host.AddFile("Show/Season 1/Show S01E02.mkv", 4320);
        host.AddFile(NewEpisode, 4321);

        // The scan waits in Stage 3 of the last level, and then right before Stage 4 writes.
        var inStage3 = new Stop();
        var inStage4 = new Stop();
        watcher.InStage3 = i => i is Episode && i.Path == host.GetPath(NewEpisode) ? inStage3.WaitAsync() : Task.CompletedTask;
        watcher.InStage4 = inStage4.WaitAsync;
        var scan = host.Scanner.QueueScan(new ScanRequest());
        foreach (var stop in new[] { inStage3, inStage4 })
        {
            await stop.Reached.WaitAsync(_timeout, TestContext.Current.CancellationToken);
            var other = watcher.Items.OfType<Series>().Single(s => s.Path == host.GetPath("Other"));

            Assert.Null(host.LibraryManager.GetItemById(other.Id));
            Assert.Equal(series.Name, host.LibraryManager.GetItemById(series.Id)!.Name);
            stop.Continue();
        }

        await scan.WaitAsync(_timeout, TestContext.Current.CancellationToken);

        // The scan itself knew them all the time.
        Assert.Equal(["New name", "Other"], watcher.SeriesInStage3.Order(StringComparer.Ordinal).Distinct());
        Assert.Equal(["New name", "Other"], watcher.SeriesInStage4.Order(StringComparer.Ordinal).Distinct());

        // And now everybody does.
        Assert.Equal("New name", host.LibraryManager.GetItemById(series.Id)!.Name);
        Assert.Equal("Other", ((Episode)host.LibraryManager.GetItemById(host.GetItem<Episode>(NewEpisode).Id)!).Series.Name);
        Assert.Empty(host.Errors);
    }

    // An album is summed up from its songs, which can ask for the album in turn.
    [Theory]
    [InlineData(CollectionType.music, "Artist/Album/CD 1/1.mp3 | Artist/Album/CD 2/2.mp3")]
    [InlineData(CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv")]
    [InlineData(CollectionType.movies, "Set [boxset]/Movies/A/A.mkv")]
    public async Task NewContainer_IsFoundByWhatIsInIt(CollectionType type, string files)
    {
        var watcher = new Watcher();
        await using var host = await CreateAsync(type, watcher, null);
        Array.ForEach(files.Split(" | "), f => host.AddFile(f, 4321));
        var checkedFolders = new ConcurrentQueue<Folder>();
        watcher.InStage3 = i =>
        {
            if (i is Folder folder)
            {
                checkedFolders.Enqueue(folder);
                Assert.All(folder.Children, c => Assert.Same(folder, c.GetParent()));
                Assert.All(folder.GetRecursiveChildren(), c => Assert.Contains(folder, c.GetParents()));
            }

            return Task.CompletedTask;
        };

        await host.ScanAsync();

        Assert.NotEmpty(checkedFolders);
        Assert.Contains(checkedFolders, f => f.GetRecursiveChildren().Any(c => !c.IsFolder));
    }

    // Playlists are read at the end of a scan. Somebody can have edited other items since the scan was done with them. A plain folder is
    // stored on its own, long before the last of what is in it.
    [Theory]
    [InlineData(CollectionType.music, "Artist/Album")]
    [InlineData(null, "Mixed")]
    public async Task ItemEditedAfterItWasSaved_IsFoundAsItIsNow(CollectionType? type, string container)
    {
        var watcher = new Watcher();
        await using var host = await CreateAsync(type, watcher, null);
        if (type is null)
        {
            // Enough for a transaction, so that the series is in the next one.
            for (var i = 0; i < 120; i++)
            {
                host.AddFile($"{container}/{i:000}/{i:000}.mkv", 5000 + i);
            }

            host.AddFile(container + "/Show/Season 1/Show S01E01.mkv", 6000);
        }
        else
        {
            host.AddFile(container + "/1.mp3", 5000);
        }

        host.AddFile("List.m3u", 4322);
        await host.ScanAsync();
        var id = host.GetItems().Single(i => i.Path == host.GetPath(container)).Id;
        var isFirstPartStored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Plans.Executed = _ =>
        {
            host.Plans.Executed = null;
            var edited = host.LibraryManager.GetItemById(id)!;
            edited.Tagline = "Mine";
            edited.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).GetAwaiter().GetResult();
            isFirstPartStored.SetResult();
        };
        string? found = null;
        watcher.InStage3 = async i =>
        {
            if (i is Playlist)
            {
                found = host.LibraryManager.GetItemById(id)!.Tagline;
            }
            else if (i is Series)
            {
                // Its season and episode only start when the scan is done with the folder around it.
                await isFirstPartStored.Task.WaitAsync(_timeout);
                await Task.Delay(200);
            }
        };

        await host.ScanAsync(ScanMode.ScanAll);

        Assert.Equal("Mine", found);
    }

    // What a plugin starts can go on when its item is done. It must not see the items for ever.
    [Fact]
    public async Task WorkThatGoesOn_OnlySeesWhatIsSaved()
    {
        var watcher = new Watcher();
        await using var host = await CreateAsync(CollectionType.tvshows, watcher, Episode);
        host.AddFile("Other/Season 1/Other S01E01.mkv", 4321);
        using var cancellation = new CancellationTokenSource();
        var isCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<BaseItem?>? leftOver = null;
        watcher.InStage3 = i =>
        {
            if (i is Episode { Series: { Name: "Other" } series })
            {
                leftOver = FindLaterAsync(series.Id);
            }

            return Task.CompletedTask;
        };
        watcher.BeforeWrite = _ => cancellation.Cancel();
        await host.Scanner.RunAsync(new ScanRequest(), null, cancellation.Token);
        isCancelled.SetResult();

        Assert.NotNull(leftOver);
        Assert.Null(await leftOver);

        async Task<BaseItem?> FindLaterAsync(Guid id)
        {
            await isCancelled.Task;
            return host.LibraryManager.GetItemById(id);
        }
    }

    // A refresh of a single item can be started by what a scan calls.
    [Fact]
    public async Task ScanWithinAnother_ComesFirst()
    {
        var (outer, both, inner) = (new Series { Id = Guid.NewGuid() }, new Series { Id = Guid.NewGuid() }, new Season { Id = Guid.NewGuid() });
        var factory = new FileScanScopeFactory([]);
        await using var outerScope = factory.Create(Guid.NewGuid());
        await using var innerScope = factory.Create(Guid.NewGuid());
        var changed = new Series { Id = both.Id };
        outerScope.AddItems([outer, both]);
        innerScope.AddItems([changed, inner]);
        Assert.Null(FileScanScope.FindInCurrent(outer.Id));
        using (outerScope.Connect())
        {
            using (innerScope.Connect())
            {
                Assert.Same(changed, FileScanScope.FindInCurrent(both.Id));
                Assert.Same(outer, FileScanScope.FindInCurrent(outer.Id));
                Assert.Same(inner, await Task.Run(() => FileScanScope.FindInCurrent(inner.Id), TestContext.Current.CancellationToken));
            }

            Assert.Same(both, FileScanScope.FindInCurrent(both.Id));
            Assert.Null(FileScanScope.FindInCurrent(inner.Id));
        }

        Assert.Null(FileScanScope.FindInCurrent(outer.Id));
    }

    private static async Task<PersistenceHost> CreateAsync(CollectionType? type, Watcher watcher, string? stored)
    {
        var host = await PersistenceHost.CreateAsync(
            new FixtureLibrary("Library", type, stored ?? "unrelated.txt"),
            s => s.AddSingleton<IEnrichmentInterceptor>(watcher).AddSingleton<IPersistenceInterceptor>(watcher));
        await host.ScanAsync();
        watcher.Items.Clear();
        watcher.SeriesInStage3.Clear();
        watcher.SeriesInStage4.Clear();
        return host;
    }

    private sealed class Stop
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _continued = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reached => _reached.Task;

        public void Continue() => _continued.TrySetResult();

        public Task WaitAsync()
        {
            _reached.TrySetResult();
            return _continued.Task.WaitAsync(_timeout);
        }
    }

    private sealed class Watcher : IEnrichmentInterceptor, IPersistenceInterceptor
    {
        public string Name => "Watcher";

        public int Order => 0;

        public ConcurrentQueue<BaseItem> Items { get; } = [];

        public ConcurrentQueue<string?> SeriesInStage3 { get; } = [];

        public ConcurrentQueue<string?> SeriesInStage4 { get; } = [];

        public Func<BaseItem, Task>? InStage3 { get; set; }

        public Func<Task>? InStage4 { get; set; }

        public Action<PersistencePlan>? BeforeWrite { get; set; }

        public async ValueTask<EnrichedItem> InterceptAsync(EnrichedItem item, ScanContext context, EnrichmentOptions options, CancellationToken cancellationToken)
        {
            Items.Enqueue(item.Item);
            if (item.Item is Episode episode)
            {
                SeriesInStage3.Enqueue(episode.Series?.Name);
            }

            if (InStage3 is { } wait)
            {
                await wait(item.Item);
            }

            return item;
        }

        public async ValueTask<PersistencePlan> BeforeWriteAsync(PersistencePlan plan, CancellationToken cancellationToken)
        {
            foreach (var episode in plan.Operations.Select(o => o.Item).OfType<Episode>())
            {
                SeriesInStage4.Enqueue(episode.Series?.Name);
            }

            BeforeWrite?.Invoke(plan);
            if (InStage4 is { } wait)
            {
                await wait();
            }

            cancellationToken.ThrowIfCancellationRequested();
            return plan;
        }
    }
}
