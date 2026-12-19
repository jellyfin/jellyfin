using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Persistence;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

[Collection(LegacyScannerTests.Name)]
public class DeletionTests
{
    [Fact]
    public async Task UnreachableRoot_DeletesNothing()
    {
        await using var host = await CreateAsync(CollectionType.movies, "A (2000)/A (2000).mkv", "B (2000)/B (2000).mkv");
        host.Remove("A (2000)");
        var (input, request) = await host.CreateInputAsync();
        Assert.Single(input.RemovedFiles);

        var result = await host.GetService<PersistenceRunner>().RunAsync(input with { IsLibraryRootReachable = false }, request, CancellationToken.None);

        Assert.True(result.Plan.IsEmpty);
        Assert.Equal(2, host.GetItems().Count);
    }

    [Fact]
    public async Task RemovedSeason_LeavesSeries()
    {
        await using var host = await CreateAsync(CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv", "Show/Season 2/Show S02E01.mkv", "Show/Season 2/Show S02E02.mkv");

        host.Remove("Show/Season 2");
        var result = (await host.ScanAsync())[0];

        Assert.Equal(["Episode", "Episode", "Season"], result.Plan.Operations.Where(o => o.Kind == PersistenceOperationKind.Delete).Select(o => o.Item!.GetType().Name));
        Assert.Equal(result.Deleted.Count, result.Plan.Operations.Count(o => o.Kind == PersistenceOperationKind.Delete));
        Assert.Equal(["Episode", "Season", "Series"], host.GetItems().Select(i => i.GetType().Name).Order());
        MoveTests.AssertConsistent(host);
    }

    [Theory]
    [InlineData("Show/Season 1/Show S01E01.mkv")]
    [InlineData("Show/Show S01E01.mkv")]
    public async Task RemovedSeries_LeavesNothing(string episode)
    {
        await using var host = await CreateAsync(CollectionType.tvshows, episode, "Show/extras/Interview.mkv", "Other/Other S01E01.mkv");
        Assert.Contains(host.GetItems(), i => i.ExtraType is not null);

        host.Remove("Show");
        await host.ScanAsync();

        Assert.All(host.GetItems().Where(i => !string.IsNullOrEmpty(i.Path)), i => Assert.StartsWith(host.GetPath("Other"), i.Path, StringComparison.Ordinal));
        Assert.Equal(["Episode", "Season", "Series"], host.GetItems().Select(i => i.GetType().Name).Order());
        Assert.Single(host.Events, "Removed Show");
        Assert.Single(host.Events, "Removed Show/extras/Interview.mkv");
    }

    [Fact]
    public async Task RemovedMovie_TakesExtrasWithIt()
    {
        await using var host = await CreateAsync(CollectionType.movies, "A (2000)/A (2000).mkv", "A (2000)/A (2000)-trailer.mkv", "B (2000)/B (2000).mkv");
        Assert.Equal(3, host.GetItems().Count);

        host.Remove("A (2000)/A (2000).mkv");
        await host.ScanAsync();

        Assert.Equal("B (2000)", Assert.Single(host.GetItems()).Name);
        Assert.Equal(["Removed A (2000)/A (2000)-trailer.mkv", "Removed A (2000)/A (2000).mkv"], host.Events);

        // The trailer has nothing that it belongs to.
        Assert.True((await host.ScanAsync())[0].Plan.IsEmpty);
    }

    [Fact]
    public async Task RemovedEpisodes_TakeMissingEpisodesWithThem()
    {
        await using var host = await CreateAsync(CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv", "Show/Season 2/Show S02E01.mkv");
        var season = host.GetItem<Season>("Show/Season 2");
        host.Save(new Episode
        {
            Id = Guid.NewGuid(),
            Name = "Missing",
            IsVirtualItem = true,
            ParentId = season.Id,
            SeasonId = season.Id,
            SeriesId = season.SeriesId,
            IndexNumber = 2,
            ParentIndexNumber = 2
        });

        host.Remove("Show/Season 2");
        await host.ScanAsync();

        Assert.Equal(3, host.GetItems().Count);
        Assert.DoesNotContain(host.GetItems(), i => i.IsVirtualItem);
        Assert.Contains("Removed Episode Missing", host.Events);
    }

    [Fact]
    public async Task ContainerWithOtherFiles_StaysUntilItsFolderIsGone()
    {
        await using var host = await CreateAsync(CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv", "Other/Other S01E01.mkv");
        host.AddFile("Show/notes.txt");

        host.Remove("Show/Season 1");
        await host.ScanAsync();
        host.GetItem<Series>("Show");
        Assert.Equal(1, host.GetItems().Count(i => i is Season));

        host.Remove("Show");
        await host.ScanAsync();

        Assert.Equal("Other", Assert.Single(host.GetItems().OfType<Series>()).Name);
        Assert.Equal(["Removed Show"], host.Events);
    }

    [Fact]
    public async Task EmptyContainer_StaysWhileDriveIsNotConnected()
    {
        await using var host = await CreateAsync(CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv");
        host.AddFile("Show/notes.txt");
        host.Remove("Show/Season 1");
        await host.ScanAsync();

        // The folder the drive is mounted on is there, but nothing is in it.
        host.Remove("Show");
        var totals = new ScanResult { Request = new ScanRequest() };
        await host.GetService<PersistenceRunner>().CompleteAsync(totals, CancellationToken.None);

        host.GetItem<Series>("Show");
    }

    [Fact]
    public async Task DeletedItem_LosesItsFilesButNotItsFolderInTheLibrary()
    {
        var externalData = new Mock<IExternalDataManager>();
        var library = new FixtureLibrary("Movies", CollectionType.movies, "A (2000)/A (2000).mkv\nB (2000)/B (2000).mkv");
        await using var host = await PersistenceHost.CreateAsync(library, s => s.AddSingleton(externalData.Object));
        await host.ScanAsync();
        var movie = host.GetItem<Movie>("A (2000)/A (2000).mkv");
        host.FileSystem.AddDirectory(movie.GetInternalMetadataPath());
        host.AddFile("A (2000)/notes.txt");

        host.Remove(movie.Path[(library.RootPath.Length + 1)..]);
        await host.ScanAsync();

        Assert.Equal([movie.GetInternalMetadataPath()], host.DeletedFolders);
        externalData.Verify(m => m.DeleteExternalItemFiles(It.Is<BaseItem>(i => i.Id.Equals(movie.Id))), Times.Once);
        externalData.Verify(m => m.DeleteExternalItemFiles(It.IsAny<BaseItem>()), Times.Once);
    }

    private static async Task<PersistenceHost> CreateAsync(CollectionType type, params string[] files)
    {
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", type, string.Join('\n', files)));
        for (var i = 0; i < files.Length; i++)
        {
            host.AddFile(files[i], 1000 + i);
        }

        await host.ScanAsync();
        return host;
    }
}
