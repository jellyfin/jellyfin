using System;
using System.Collections.Generic;
using System.IO;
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

[Collection(ServerHostTests.Name)]
public class DeletionTests
{
    [Fact]
    public async Task UnreachableRoot_DeletesNothing()
    {
        await using var host = await CreateAsync(CollectionType.movies, "A (2000)/A (2000).mkv", "B (2000)/B (2000).mkv");
        host.Remove("A (2000)");
        var (input, request) = await host.CreateInputAsync();
        Assert.Single(input.RemovedFiles);

        var result = await host.GetService<PersistenceRunner>().RunAsync(input with { IsLibraryRootReachable = false }, request, host.CreateScope(), CancellationToken.None);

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

    /// <summary>
    /// Such a series and its seasons have no folder, so the episodes are not in the folder of either.
    /// </summary>
    /// <param name="type">The type of the library.</param>
    /// <param name="folder">The folder that the episodes lie in, which is not that of the series.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(CollectionType.tvshows, "")]
    [InlineData(null, "")]
    [InlineData(null, "Downloads/")]
    public async Task RemovedEpisodeOfASeriesWithoutFolder_LeavesTheOthers(CollectionType? type, string folder)
    {
        await using var host = await CreateAsync(type, folder + "Show S01E01.mkv", folder + "Show S01E02.mkv", folder + "Show S01E03.mkv", "Other/Season 1/Other S01E01.mkv");
        var before = host.GetItems();
        var removed = Assert.Single(before, i => i.Path == host.GetPath(folder + "Show S01E02.mkv"));

        host.Remove(folder + "Show S01E02.mkv");
        await host.ScanAsync();

        Assert.Equal(before.Select(i => i.Id).Where(id => !id.Equals(removed.Id)).Order(), host.GetItems().Select(i => i.Id).Order());
        MoveTests.AssertConsistent(host);

        // The series goes with its last episode.
        host.Remove(folder + "Show S01E01.mkv");
        host.Remove(folder + "Show S01E03.mkv");
        await host.ScanAsync();

        Assert.Equal(host.GetPath("Other"), Assert.Single(host.GetItems().OfType<Series>()).Path);
        MoveTests.AssertConsistent(host);
    }

    [Theory]
    [InlineData(CollectionType.tvshows, "")]
    [InlineData(null, "Downloads/")]
    public async Task ReplacedEpisodeOfASeriesWithoutFolder_LeavesTheNewOne(CollectionType? type, string folder)
    {
        await using var host = await CreateAsync(type, folder + "Show S01E01.mkv", "Other/Season 1/Other S01E01.mkv");

        host.Remove(folder + "Show S01E01.mkv");
        host.AddFile(folder + "Show S01E02.mkv", 5555);
        await host.ScanAsync();

        host.GetItem<Episode>(folder + "Show S01E02.mkv");
        MoveTests.AssertConsistent(host);
    }

    [Fact]
    public async Task RemovedSeasonFolder_LeavesTheEpisodesNextToIt()
    {
        await using var host = await CreateAsync(CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv", "Show/Show S01E02.mkv");
        var episode = host.GetItem<Episode>("Show/Show S01E02.mkv");
        Assert.Equal(host.GetItem<Season>("Show/Season 1").Id, episode.SeasonId);

        host.Remove("Show/Season 1");
        await host.ScanAsync();

        Assert.Equal(episode.Id, host.GetItem<Episode>("Show/Show S01E02.mkv").Id);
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

    /// <summary>
    /// A folder without episodes is no series yet, so there is nothing that the trailer belongs to.
    /// </summary>
    /// <param name="mode">The mode of the scans.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(ScanMode.ScanChanged)]
    [InlineData(ScanMode.ScanAll)]
    public async Task ExtraMovedAwayFromEverything_IsDeletedUntilItBelongsToSomething(ScanMode mode)
    {
        const string Trailer = "New/New S01E01-trailer.mkv";
        await using var host = await CreateAsync(CollectionType.tvshows, "Show/Show S01E01.mkv", "Show/New S01E01-trailer.mkv");
        Assert.Contains(host.GetItems(), i => i.ExtraType is not null);

        host.Move("Show/New S01E01-trailer.mkv", Trailer);
        await host.ScanAsync(mode);

        Assert.DoesNotContain(host.GetItems(), i => i.ExtraType is not null);
        await host.ScanAsync(mode);
        Assert.Empty(host.Events);

        host.AddFile("New/New S01E01.mkv", 5555);
        await host.ScanAsync(mode);

        Assert.Equal(host.GetItem<Series>("New").Id, host.GetItem<Trailer>(Trailer).OwnerId);
        await host.ScanAsync(mode);
        Assert.Empty(host.Events);
    }

    [Fact]
    public async Task StoredExtraWithoutOwner_IsDeleted()
    {
        await using var host = await CreateAsync(CollectionType.tvshows, "Show/Show S01E01.mkv");
        const string Path = "New/New S01E01-trailer.mkv";
        host.AddFile(Path, 5555);
        host.Save(new Trailer { Id = Guid.NewGuid(), Name = "New", Path = host.GetPath(Path), ExtraType = MediaBrowser.Model.Entities.ExtraType.Trailer });

        await host.ScanAsync();

        Assert.DoesNotContain(host.GetItems(), i => i.ExtraType is not null);
        await host.ScanAsync();
        Assert.Empty(host.Events);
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

    /// <summary>
    /// What belongs to a deleted file is deleted with it, but not if it belongs to something else from now on.
    /// </summary>
    /// <param name="type">The type of the library.</param>
    /// <param name="extra">What belongs to the file.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(CollectionType.movies, "A (2000)/trailers/Teaser.mkv")]
    [InlineData(CollectionType.movies, "A (2000)/A (2000)-trailer.mkv")]
    [InlineData(CollectionType.movies, "A (2000)/theme.mp3")]
    [InlineData(null, "A (2000)/trailers/Teaser.mkv")]
    public async Task ReplacedFile_LeavesItsExtrasToTheNewOne(CollectionType? type, string extra)
    {
        const string Old = "A (2000)/A (2000) 720p.mkv";
        const string New = "A (2000)/A (2000) 1080p.mkv";
        await using var host = await CreateAsync(type, Old, extra, "B (2000)/B (2000).mkv");
        var id = GetItem(extra).Id;
        Assert.Equal(GetItem(Old).Id, GetItem(extra).OwnerId);

        host.Remove(Old);
        host.AddFile(New, 5555);
        await host.ScanAsync();

        Assert.Equal((id, GetItem(New).Id), (GetItem(extra).Id, GetItem(extra).OwnerId));
        Assert.DoesNotContain(host.GetItems(), i => i.Path == host.GetPath(Old));
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);

        BaseItem GetItem(string path) => Assert.Single(host.GetItems(), i => i.Path == host.GetPath(path));
    }

    [Theory]
    [InlineData(CollectionType.movies, "A (2000)/A (2000)-cd1.mkv", "A (2000)/A (2000)-cd2.mkv")]
    [InlineData(null, "A (2000)/A (2000)-cd1.mkv", "A (2000)/A (2000)-cd2.mkv")]
    [InlineData(CollectionType.homevideos, "A (2000)/A (2000)-cd1.mkv", "A (2000)/A (2000)-cd2.mkv")]
    [InlineData(CollectionType.tvshows, "Show/Season 1/Show S01E01 part 1.mkv", "Show/Season 1/Show S01E01 part 2.mkv")]
    public async Task RemovedFirstPart_LeavesTheSecondAsAVideoOfItsOwn(CollectionType? type, string first, string second)
    {
        await using var host = await CreateAsync(type, first, second, "Other/Season 1/Other S01E01.mkv");
        var before = Assert.Single(host.GetItems(), i => i.Path == host.GetPath(first));
        Assert.Equal(before.Id, Assert.Single(host.GetItems(), i => i.Path == host.GetPath(second)).OwnerId);

        host.Remove(first);
        await host.ScanAsync();

        var after = Assert.Single(host.GetItems(), i => i.Path == host.GetPath(second));
        Assert.Equal((before.GetType(), Guid.Empty), (after.GetType(), after.OwnerId));
        Assert.DoesNotContain(host.GetItems(), i => i.Path == host.GetPath(first));
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    [Theory]
    [InlineData("A (2000)/A (2000) - 1080p.mkv", "A (2000)/A (2000) - 720p.mkv")]
    [InlineData("A (2000)/A (2000)-cd1.mkv", "A (2000)/A (2000)-cd2.mkv")]
    public async Task RemovedVersionOrPart_LeavesExtrasToTheOther(string first, string second)
    {
        const string Trailer = "A (2000)/trailers/Teaser.mkv";
        await using var host = await CreateAsync(CollectionType.movies, first, second, Trailer);
        var id = host.GetItem<Trailer>(Trailer).Id;

        host.Remove(first);
        await host.ScanAsync();

        Assert.Equal((id, host.GetItem<Movie>(second).Id), (host.GetItem<Trailer>(Trailer).Id, host.GetItem<Trailer>(Trailer).OwnerId));
        Assert.Equal(2, host.GetItems().Count);
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    // While a folder is copied, the sample is often there first.
    [Theory]
    [InlineData(CollectionType.movies, ScanMode.ScanChanged)]
    [InlineData(CollectionType.movies, ScanMode.ScanAll)]
    [InlineData(null, ScanMode.ScanChanged)]
    public async Task Sample_IsReplacedByTheVideoItIsOf(CollectionType? type, ScanMode mode)
    {
        const string Sample = "Up (2009)/Up (2009) sample.mkv";
        const string Movie = "Up (2009)/Up (2009).mkv";
        await using var host = await CreateAsync(type, Sample, "Alien (1979)/Alien (1979).mkv");
        host.GetItem<Movie>(Sample);

        host.AddFile(Movie, 5555);
        await host.ScanAsync(mode);

        Assert.Equal(["Alien (1979)/Alien (1979).mkv", Movie], GetVideos());
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);

        host.Remove(Movie);
        await host.ScanAsync(mode);

        Assert.Equal(["Alien (1979)/Alien (1979).mkv", Sample], GetVideos());

        List<string> GetVideos()
            => host.GetItems().OfType<Video>().Select(v => v.Path[(host.Library.RootPath.Length + 1)..].Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();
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

    /// <summary>
    /// The folders of a library can have similar names. What is next to a deleted file is looked at again, for which the scan has to
    /// know the folder of the library that it lies in.
    /// </summary>
    /// <param name="type">The type of the library.</param>
    /// <param name="folder">The other folder of the library, next to "Library".</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(null, "Library2")]
    [InlineData(null, "Library2/")]
    [InlineData(null, "library")]
    [InlineData(null, "Library 2")]
    [InlineData(CollectionType.movies, "Library2")]
    [InlineData(CollectionType.homevideos, "Library2")]
    [InlineData(CollectionType.tvshows, "Library2")]
    public async Task RemovedFile_InASecondFolderOfTheLibrary_LeavesTheOthers(CollectionType? type, string folder)
    {
        await using var host = await CreateAsync(type, "Show/Season 1/Show S01E01.mkv");
        var path = Path.GetFullPath(Path.Combine(host.Library.RootPath, "..", folder));
        host.FileSystem.AddShortcut(Path.Combine(FixtureLibrary.MemoryRoot, "config", "root", "default", "Library", "Second.mblink"), path);
        string[] files = ["Films/Heat (1995).mkv", "Films/Seven (1995).mkv", "Films/Up (2009).mkv", "Alien (1979)/Alien (1979).mkv", "Alien (1979)/Alien (1979) - 4k.mkv"];
        for (var i = 0; i < files.Length; i++)
        {
            host.FileSystem.AddFile(Path.Combine(path, files[i]), 2000 + i);
        }

        await host.LibraryManager.ValidateTopLibraryFolders(CancellationToken.None);
        await host.ScanAsync();
        var before = host.GetItems();

        foreach (var file in new[] { files[1], files[4] })
        {
            host.FileSystem.Remove(Path.Combine(path, file));
        }

        await host.ScanAsync();

        Assert.Equal(
            before.Where(i => i.Path is null || (!i.Path.EndsWith("Seven (1995).mkv", StringComparison.Ordinal) && !i.Path.EndsWith("4k.mkv", StringComparison.Ordinal))).Select(i => i.Path).Order(StringComparer.Ordinal),
            host.GetItems().Select(i => i.Path).Order(StringComparer.Ordinal));
        Assert.Empty(host.GetItems().Select(i => i.Id).Except(before.Select(i => i.Id)));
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
        await host.GetService<PersistenceRunner>().CompleteAsync(totals, host.CreateScope(), CancellationToken.None);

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

    private static async Task<PersistenceHost> CreateAsync(CollectionType? type, params string[] files)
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
