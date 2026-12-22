using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.FileScan;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Aggregation;

public class FileScanScopeTests
{
    private static readonly ContainerKey _key = ContainerKey.FromPath(ContainerKind.Folder, "/media/A");

    [Fact]
    public async Task EnrichedChildren_AreTakenOnceByTheirParent()
    {
        await using var scope = CreateScope();
        var (album, otherAlbum) = (CreateContainer(_key), CreateContainer(ContainerKey.FromPath(ContainerKind.Folder, "/media/B")));
        (album.Item.Id, otherAlbum.Item.Id) = (Guid.NewGuid(), Guid.NewGuid());
        var song = AddChild(album.Item.Id, album);
        AddChild(otherAlbum.Item.Id, otherAlbum);

        // Its parent is not a container of the scan, such as a movie in the library folder.
        var movieParentId = Guid.NewGuid();
        AddChild(movieParentId, album);

        Assert.Equal([song], scope.TakeEnrichedChildren(album.Item.Id));
        Assert.Empty(scope.TakeEnrichedChildren(movieParentId));

        // Nobody would ever ask for it again.
        AddChild(album.Item.Id, album);
        Assert.Empty(scope.TakeEnrichedChildren(album.Item.Id));

        BaseItem AddChild(Guid parentId, ContainerInfo container)
        {
            var item = new Video { Id = Guid.NewGuid(), ParentId = parentId };
            scope.AddEnrichedItem(new EnrichedItem { Item = item, Source = new IdentifiedItem { Item = item, Containers = [container] } });
            return item;
        }
    }

    [Fact]
    public async Task ChangedItem_IsRecordedForEveryContainerItLiesIn()
    {
        await using var scope = CreateScope();
        var (album, disc, otherDisc) = (CreateContainer(_key), CreateContainer(ContainerKey.FromPath(ContainerKind.Folder, "/media/A/CD1")), CreateContainer(ContainerKey.FromPath(ContainerKind.Folder, "/media/A/CD2")));
        (album.Item.Id, disc.Item.Id, otherDisc.Item.Id) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        Add(false, album, otherDisc);
        Assert.False(scope.HasChangedContent(album.Item.Id));

        Add(true, album, disc);
        Assert.Equal((true, true, false), (scope.HasChangedContent(album.Item.Id), scope.HasChangedContent(disc.Item.Id), scope.HasChangedContent(otherDisc.Item.Id)));

        void Add(bool hasChanged, params ContainerInfo[] containers)
        {
            var item = new Video { Id = Guid.NewGuid(), ParentId = containers[^1].Item.Id };
            scope.AddEnrichedItem(new EnrichedItem { Item = item, Source = new IdentifiedItem { Item = item, Containers = containers }, MetadataChanged = hasChanged });
        }
    }

    [Fact]
    public async Task ParallelCallers_ResolveEachKeyOnce()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = CreateScope();
        var keys = Enumerable.Range(0, 10).Select(i => ContainerKey.FromPath(ContainerKind.Folder, $"/media/{i}")).ToList();
        var resolutions = new ConcurrentBag<ContainerKey>();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var callers = Enumerable.Range(0, 1000).Select(i => Task.Run(
            async () =>
            {
                await start.Task;
                return await scope.GetOrAddContainerAsync(
                    keys[i % keys.Count],
                    async (key, ct) =>
                    {
                        resolutions.Add(key);
                        await Task.Delay(20, ct);
                        return CreateContainer(key);
                    },
                    cancellationToken);
            },
            cancellationToken)).ToList();
        start.SetResult();
        var containers = await Task.WhenAll(callers);

        Assert.Equal(keys.Select(k => k.Key), resolutions.Select(k => k.Key).Order(StringComparer.Ordinal));
        Assert.Equal(10, containers.Distinct().Count());
        Assert.Equal(10, scope.GetContainers().Count);
    }

    [Fact]
    public async Task SlowKey_DoesNotBlockOthers()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = CreateScope();
        var gate = new TaskCompletionSource<ContainerInfo>();

        var slow = scope.GetOrAddContainerAsync(_key, (_, _) => new ValueTask<ContainerInfo>(gate.Task), cancellationToken).AsTask();
        var waiting = scope.GetOrAddContainerAsync(_key, Fail, cancellationToken).AsTask();
        var other = ContainerKey.FromPath(ContainerKind.Folder, "/media/B");
        await scope.GetOrAddContainerAsync(other, (k, _) => ValueTask.FromResult(CreateContainer(k)), cancellationToken);

        Assert.False(slow.IsCompleted);
        Assert.False(waiting.IsCompleted);
        Assert.False(scope.TryGetContainer(_key, out _));
        Assert.Equal(other, Assert.Single(scope.GetContainers()).Key);

        gate.SetResult(CreateContainer(_key));
        Assert.Same(await slow, await waiting);
        Assert.True(scope.TryGetContainer(_key, out _));
    }

    [Fact]
    public async Task FailedResolution_ReachesWaitersAndIsTriedAgain()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = CreateScope();
        var gate = new TaskCompletionSource<ContainerInfo>();

        var first = scope.GetOrAddContainerAsync(_key, (_, _) => new ValueTask<ContainerInfo>(gate.Task), cancellationToken).AsTask();
        var waiting = scope.GetOrAddContainerAsync(_key, Fail, cancellationToken).AsTask();
        gate.SetException(new IOException());

        await Assert.ThrowsAsync<IOException>(() => first);
        await Assert.ThrowsAsync<IOException>(() => waiting);
        Assert.NotNull(await scope.GetOrAddContainerAsync(_key, (k, _) => ValueTask.FromResult(CreateContainer(k)), cancellationToken));
    }

    [Fact]
    public async Task CancelledResolution_IsTakenOverByWaiter()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = CreateScope();
        using var firstCaller = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var first = scope.GetOrAddContainerAsync(
            _key,
            async (k, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return CreateContainer(k);
            },
            firstCaller.Token).AsTask();
        var waiting = scope.GetOrAddContainerAsync(_key, (k, _) => ValueTask.FromResult(CreateContainer(k)), cancellationToken).AsTask();
        Assert.False(waiting.IsCompleted);
        await firstCaller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(_key, (await waiting).Key);
    }

    [Fact]
    public async Task WaitingCaller_CanCancelOnItsOwn()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = CreateScope();
        using var secondCaller = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var gate = new TaskCompletionSource<ContainerInfo>();

        var first = scope.GetOrAddContainerAsync(_key, (_, _) => new ValueTask<ContainerInfo>(gate.Task), cancellationToken).AsTask();
        var second = scope.GetOrAddContainerAsync(_key, Fail, secondCaller.Token).AsTask();
        await secondCaller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        gate.SetResult(CreateContainer(_key));
        Assert.NotNull(await first);
    }

    [Fact]
    public async Task Resolvers_LastOneOfAKindIsUsed()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = new FileScanScopeFactory([new Resolver("Built-in"), new Resolver("Plugin")]).Create(Guid.NewGuid());
        var context = ScanContextFactory.Create(new InMemoryFileSystem(), "/media", scope: scope);
        var result = CreateResult("/media/A/1.mkv", _key);

        Assert.Equal("Plugin", (await scope.GetOrAddContainerAsync(_key, result, context, cancellationToken)).Item.Name);

        var unknown = ContainerKey.FromPath(ContainerKind.Series, "/media/A");
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await scope.GetOrAddContainerAsync(unknown, result, context, cancellationToken));
    }

    [Fact]
    public async Task Items_AreRecordedByContainerOfBestCandidate()
    {
        await using var scope = CreateScope();
        var other = ContainerKey.FromPath(ContainerKind.Folder, "/media/B");
        var first = CreateResult("/media/A/1.mkv", _key);
        var second = CreateResult("/media/A/2.mkv", _key) with
        {
            Candidates =
            [
                new IdentificationCandidate { Kind = MediaKind.Movie, Confidence = 0.5, Containers = [other] },
                new IdentificationCandidate { Kind = MediaKind.Episode, Confidence = 0.7, Containers = [_key] }
            ]
        };

        scope.AddItem(first);
        scope.AddItem(second);
        scope.AddItem(IdentificationResult.NotAnItem(first.File));

        Assert.Equal([first, second], scope.GetItems(_key));
        Assert.Empty(scope.GetItems(other));
        Assert.Equal([first, second], scope.GetAllItems());
    }

    [Fact]
    public async Task DisposedScope_IsEmptyAndUnusable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var scope = CreateScope();
        await scope.GetOrAddContainerAsync(_key, (k, _) => ValueTask.FromResult(CreateContainer(k)), cancellationToken);
        scope.AddItem(CreateResult("/media/A/1.mkv", _key));

        await scope.DisposeAsync();

        Assert.Empty(scope.GetContainers());
        Assert.Empty(scope.GetAllItems());
        Assert.Empty(scope.GetItems(_key));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await scope.GetOrAddContainerAsync(_key, Fail, cancellationToken));
        Assert.Throws<ObjectDisposedException>(() => scope.AddItem(CreateResult("/media/A/1.mkv", _key)));
    }

    private static FileScanScope CreateScope() => new FileScanScopeFactory([]).Create(Guid.NewGuid());

    private static ContainerInfo CreateContainer(ContainerKey key) => new() { Key = key, Item = new Folder { Name = key.Name } };

    private static IdentificationResult CreateResult(string path, params ContainerKey[] containers)
        => new()
        {
            File = new ScannedFile { Path = path, LibraryId = Guid.Empty },
            Candidates = [new IdentificationCandidate { Kind = MediaKind.Movie, Containers = containers }]
        };

    private static ValueTask<ContainerInfo> Fail(ContainerKey key, CancellationToken cancellationToken)
        => throw new InvalidOperationException("The container must not be resolved by this caller.");

    private sealed class Resolver(string name) : IContainerResolver
    {
        public ContainerKind Kind => ContainerKind.Folder;

        public ValueTask<ContainerInfo> ResolveAsync(ContainerKey key, IdentificationResult source, ScanContext context, CancellationToken cancellationToken)
            => ValueTask.FromResult(new ContainerInfo { Key = key, Item = new Folder { Name = name } });
    }
}
