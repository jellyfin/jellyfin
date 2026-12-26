using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Persistence;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.PostProcessing;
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

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// What happens around the transaction: events, savers, follow-up jobs and errors.
/// </summary>
[Collection(ServerHostTests.Name)]
public class CommitTests
{
    private const string A = "A (2000)/A (2000).mkv";
    private const string B = "B (2000)/B (2000).mkv";
    private const string C = "C (2000)/C (2000).mkv";

    [Fact]
    public async Task Events_ComeInOrderAndAfterTheCommit()
    {
        var library = CreateLibrary(A, B);
        library.SetMetadata(B, i => i.Name = "Old");
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        var removed = host.GetItem<Movie>(A);

        host.Remove("A (2000)");
        host.AddFile(C, 7777);
        host.FileSystem.AddFile(host.GetPath(B), 2048, DateTime.UtcNow);
        library.SetMetadata(B, i => i.Name = "New");
        var checks = 0;
        void Check(object? sender, ItemChangeEventArgs e)
        {
            checks++;

            // What is gone is deleted at the end, after everything that could turn out to be the same item.
            Assert.Equal(checks < 3, host.LibraryManager.GetItemById(removed.Id) is not null);
            Assert.Equal("New", host.LibraryManager.GetItemById(host.GetItem<Movie>(B).Id)!.Name);
            host.GetItem<Movie>(C);
            Assert.Equal(host.LibraryManager.RootFolder.Children.Single().Id, e.Parent!.Id);
        }

        host.LibraryManager.ItemAdded += Check;
        host.LibraryManager.ItemUpdated += Check;
        host.LibraryManager.ItemRemoved += Check;
        await host.ScanAsync();

        Assert.Equal([$"Added {C}", $"Updated {B}", $"Removed {A}"], host.Events);
        Assert.Equal(3, checks);
    }

    [Fact]
    public async Task Failure_LeavesNothingBehind()
    {
        var saver = new RecordingSaver();
        var queue = new RecordingQueue();
        var library = CreateLibrary(A);
        library.People[A] = [new PersonInfo { Name = "Actor", Type = PersonKind.Actor }];
        await using var host = await PersistenceHost.CreateAsync(library, s => s.AddSingleton<IMetadataSaver>(saver).AddSingleton<IPostProcessingQueue>(queue));
        library.SetMetadata(A, _ => { });
        Execute(host, "CREATE TRIGGER Fail BEFORE INSERT ON Peoples BEGIN SELECT RAISE(ABORT, 'Broken'); END");

        var (input, request) = await host.CreateInputAsync();
        var result = await host.GetService<PersistenceRunner>().RunAsync(input, request, host.CreateScope(), CancellationToken.None);
        await host.GetService<Scanner.Persistence.Savers.MetadataSaveQueue>().SaveAsync(CancellationToken.None);

        Assert.False(result.Committed);
        Assert.Contains("Broken", result.Error!.ToString(), StringComparison.Ordinal);
        Assert.Empty(host.GetItems());
        Assert.Empty(host.Events);
        Assert.Empty(saver.Saved);
        Assert.Empty(queue.Jobs);
        Assert.Empty(result.Inserted);
        Assert.All(result.Plan.Operations, o => Assert.Null(host.LibraryManager.GetItemById(o.ItemId)));
        Assert.Single(host.Errors);
    }

    // The keys of an item are up to its type, which can be one of a plugin.
    [Fact]
    public async Task ItemWithoutKeys_OnlyKeepsItsOwnPartOut()
    {
        var breaker = new Mock<IPersistenceInterceptor>();
        breaker.Setup(b => b.Name).Returns("Breaker");
        breaker.Setup(b => b.BeforeWriteAsync(It.IsAny<PersistencePlan>(), It.IsAny<CancellationToken>())).Returns((PersistencePlan plan, CancellationToken _) => ValueTask.FromResult(plan with
        {
            Operations = plan.Operations.Select(o => o.Item is Movie { Path: var path } movie && path.EndsWith("A (2000).mkv", StringComparison.Ordinal) ? o with { Item = new MovieWithoutKeys { Id = movie.Id, Path = path } } : o).ToList()
        }));
        await using var host = await PersistenceHost.CreateAsync(CreateLibrary(A, B), s => s.AddSingleton(breaker.Object));

        var result = await host.GetService<ILibraryScanner>().RunAsync(new ScanRequest(), null, CancellationToken.None);

        Assert.Equal((ScanStatus.Completed, null), (result.Status, result.Error));
        Assert.Equal([host.GetPath(B)], host.GetItems().OfType<Movie>().Select(m => m.Path));
        Assert.All(host.Errors, e => Assert.Contains("No keys", e, StringComparison.Ordinal));
        Assert.NotEmpty(host.Errors);
    }

    // The keys of an episode start with those of its series.
    [Fact]
    public async Task SeriesChangedByAPlugin_ChangesTheKeysOfItsEpisodes()
    {
        var plugin = new Mock<IPersistenceInterceptor>();
        plugin.Setup(b => b.Name).Returns("Plugin");
        plugin.Setup(b => b.BeforeWriteAsync(It.IsAny<PersistencePlan>(), It.IsAny<CancellationToken>())).Returns((PersistencePlan plan, CancellationToken _) => ValueTask.FromResult(plan with
        {
            Operations = plan.Operations.Select(o => o.Item is Series series
                ? o with { Item = new Series { Id = series.Id, ParentId = series.ParentId, Name = series.Name, Path = series.Path, ProviderIds = new() { ["Tvdb"] = "777" } } }
                : o).ToList()
        }));
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Shows", CollectionType.tvshows, "Show/Season 1/Show S01E02.mkv"), s => s.AddSingleton(plugin.Object));

        await host.ScanAsync();

        var keys = host.Plans.Results.SelectMany(r => r.Plan.Operations).Single(o => o.Item is Episode).UserDataKeys;
        Assert.Contains("777001002", keys);
    }

    [Fact]
    public async Task Cancellation_StoresNothing()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateLibrary(A));
        var (input, request) = await host.CreateInputAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.GetService<PersistenceRunner>().RunAsync(input, request, host.CreateScope(), new CancellationToken(true)));

        Assert.Empty(host.GetItems());
        Assert.Empty(host.Events);
        Assert.Empty(host.Errors);
    }

    [Fact]
    public async Task Savers_RunForNewMetadataOnly()
    {
        var saver = new RecordingSaver();
        var library = CreateLibrary(A, B);
        await using var host = await PersistenceHost.CreateAsync(library, s => s.AddSingleton<IMetadataSaver>(saver));
        host.AddFile(A, 1111);

        await host.ScanAsync();
        Assert.Equal([host.GetPath(A), host.GetPath(B)], saver.Saved.Order());
        var movie = host.GetItem<Movie>(A);
        Assert.True(movie.DateLastSaved >= saver.LastSave, $"{movie.DateLastSaved:O} is before {saver.LastSave:O}");

        saver.Saved.Clear();
        await host.ScanAsync();
        await host.ScanAsync(ScanMode.ScanAll);
        Assert.Empty(saver.Saved);

        host.Move("A (2000)", "A");
        await host.ScanAsync();
        Assert.Equal([host.GetPath("A/A (2000).mkv")], saver.Saved);

        saver.Saved.Clear();
        host.FileSystem.AddFile(host.GetPath(B), 2048, DateTime.UtcNow);
        library.SetMetadata(B, i => i.Overview = "New");
        await host.ScanAsync();
        Assert.Equal([host.GetPath(B)], saver.Saved);
    }

    [Fact]
    public async Task Savers_DoNotRunForItemThatOnlyLostItsVersion()
    {
        var saver = new RecordingSaver();
        await using var host = await PersistenceHost.CreateAsync(CreateLibrary("A (2000)/A (2000) - 1.mkv", "A (2000)/A (2000) - 2.mkv"), s => s.AddSingleton<IMetadataSaver>(saver));
        await host.ScanAsync();
        saver.Saved.Clear();

        host.Remove("A (2000)/A (2000) - 2.mkv");
        await host.ScanAsync();

        Assert.Contains("Updated A (2000)/A (2000) - 1.mkv", host.Events);
        Assert.Empty(saver.Saved);
    }

    [Fact]
    public async Task BrokenSaver_DoesNotStopTheOthers()
    {
        var saver = new RecordingSaver { FailsFor = "A (2000)" };
        await using var host = await PersistenceHost.CreateAsync(CreateLibrary(A, B), s => s.AddSingleton<IMetadataSaver>(saver));
        var (input, request) = await host.CreateInputAsync();

        var result = await host.GetService<PersistenceRunner>().RunAsync(input, request, host.CreateScope(), CancellationToken.None);
        await host.GetService<Scanner.Persistence.Savers.MetadataSaveQueue>().SaveAsync(CancellationToken.None);

        Assert.True(result.Committed);
        Assert.Equal([host.GetPath(B)], saver.Saved);
    }

    [Fact]
    public async Task NewAndChangedFiles_AreQueuedForFollowUp()
    {
        var queue = new RecordingQueue();
        await using var host = await PersistenceHost.CreateAsync(CreateLibrary(A, B), s => s.AddSingleton<IPostProcessingQueue>(queue));
        await host.ScanAsync();
        Assert.Equal(host.GetItems().Select(i => i.Id).Order(), queue.Jobs.Where(j => j.JobType == PostProcessingJobTypes.Trickplay).Select(j => j.ItemId).Order());

        queue.Jobs.Clear();
        await host.ScanAsync();
        Assert.Empty(queue.Jobs);

        host.FileSystem.AddFile(host.GetPath(B), 2048, DateTime.UtcNow);
        await host.ScanAsync();
        Assert.All(queue.Jobs, j => Assert.Equal(host.GetItem<Movie>(B).Id, j.ItemId));
        Assert.Contains(queue.Jobs, j => j.JobType == PostProcessingJobTypes.Trickplay);
    }

    private static FixtureLibrary CreateLibrary(params string[] files) => new("Movies", CollectionType.movies, string.Join('\n', files));

    private static void Execute(PersistenceHost host, string sql)
    {
        using var context = host.CreateDbContext();
        context.Database.ExecuteSqlRaw(sql);
    }

    private sealed class RecordingSaver : IMetadataSaver
    {
        public string Name => "Recording";

        public string? FailsFor { get; init; }

        public List<string> Saved { get; } = [];

        public DateTime LastSave { get; private set; }

        public bool IsEnabledFor(BaseItem item, ItemUpdateType updateType) => item is Movie && updateType >= ItemUpdateType.MetadataImport;

        public Task SaveAsync(BaseItem item, CancellationToken cancellationToken)
        {
            if (FailsFor is not null && item.Path.Contains(FailsFor, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Cannot save");
            }

            LastSave = DateTime.UtcNow;
            Saved.Add(item.Path);
            return Task.CompletedTask;
        }
    }

    private sealed class MovieWithoutKeys : Movie
    {
        public override List<string> GetUserDataKeys() => throw new InvalidOperationException("No keys");
    }
}
