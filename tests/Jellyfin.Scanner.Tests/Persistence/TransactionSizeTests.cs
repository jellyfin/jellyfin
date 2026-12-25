using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// How much of a library goes into one transaction, which holds the database writer while it is written.
/// </summary>
[Collection(ServerHostTests.Name)]
public class TransactionSizeTests
{
    // More than twice the size up to which subtrees are combined, so that a folder holding them all is several transactions.
    private const int Count = 250;

    // Subtrees are combined up to this size, and a movie with its folder is one more.
    private const int MaxSaves = 101;

    [Theory]
    [InlineData(ScanMode.ScanChanged)]
    [InlineData(ScanMode.ScanAll)]
    public async Task MoviesInOnePlainFolder_AreNotOneTransaction(ScanMode mode)
    {
        await using var host = await PersistenceHost.CreateAsync(CreateLibrary(Movies("All")));
        await host.ScanAsync();
        if (mode == ScanMode.ScanAll)
        {
            await host.ScanAsync(ScanMode.ScanAll);
        }

        AssertSmallTransactions(host);
        var folder = host.GetItem<Folder>("All");
        var movies = host.GetItems().OfType<Movie>().ToList();
        Assert.Equal(Count, movies.Count);
        Assert.All(movies, m => Assert.Equal(folder.Id, m.ParentId));
        AssertInLibrary(host, movies);
    }

    [Fact]
    public async Task NewFilesInStoredFolder_AreNotOneTransaction()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateLibrary(Movies("All", 2)));
        await host.ScanAsync();
        var folder = host.GetItem<Folder>("All");
        foreach (var file in Movies("All", Count).Skip(2))
        {
            host.AddFile(file);
        }

        await host.ScanAsync();

        AssertSmallTransactions(host);
        var movies = host.GetItems().OfType<Movie>().ToList();
        Assert.Equal(Count, movies.Count);
        Assert.All(movies, m => Assert.Equal(folder.Id, m.ParentId));
        AssertInLibrary(host, movies);
    }

    [Fact]
    public async Task Series_StayOneTransactionWithTheirSeasons()
    {
        var files = Episodes("Alpha").Concat(Episodes("Beta")).ToArray();
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Shows", CollectionType.tvshows, string.Join('\n', files)));

        await host.ScanAsync();

        foreach (var name in new[] { "Alpha", "Beta" })
        {
            var series = host.GetItem<Series>(name);
            var plan = Assert.Single(host.Plans.Results, r => r.Inserted.Contains(series.Id));
            Assert.Equal(Count + 2, plan.Inserted.Count);
        }

        AssertInLibrary(host, host.GetItems().OfType<Episode>());
    }

    [Fact]
    public async Task RenamedFolder_StaysWithItsFilesAndKeepsThem()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateLibrary(Movies("All")));
        await host.ScanAsync();
        var folder = host.GetItem<Folder>("All");
        var ids = host.GetItems().OfType<Movie>().Select(m => m.Id).ToHashSet();

        host.Move("All", "Renamed");
        var results = await host.ScanAsync();

        // The files may have been moved, so the new folder is matched to the old one together with them.
        Assert.Equal(Count + 1, results[0].Moved.Count);
        Assert.Equal(folder.Id, host.GetItem<Folder>("Renamed").Id);
        Assert.Equal(ids, host.GetItems().OfType<Movie>().Select(m => m.Id).ToHashSet());
        AssertInLibrary(host, host.GetItems().OfType<Movie>());
    }

    [Fact]
    public async Task NewFolderWhileAnotherFileIsRemoved_IsNotOneTransaction()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateLibrary(Movies("Old", 1)));
        await host.ScanAsync();

        // None of the new files has the size of the removed one, so none of them can have been moved.
        host.Remove("Old/Movie 1 (2000).mkv");
        foreach (var file in Movies("All"))
        {
            host.AddFile(file, 2048);
        }

        await host.ScanAsync();

        AssertSmallTransactions(host);
        var folder = host.GetItem<Folder>("All");
        var movies = host.GetItems().OfType<Movie>().ToList();
        Assert.Equal(Count, movies.Count);
        Assert.All(movies, m => Assert.Equal(folder.Id, m.ParentId));
        AssertInLibrary(host, movies);
    }

    // The first transaction already deletes the item that the outer folder was, before those in the inner one had their turn.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(150)]
    public async Task FolderPutIntoAnotherItem_KeepsWhatIsInLaterTransactions(int newVideos)
    {
        var files = Movies("Trip/Day 1");
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Home", CollectionType.homevideos, string.Join('\n', files)));
        await host.ScanAsync();
        var videos = host.GetItems().OfType<Video>().ToArray();
        foreach (var video in videos)
        {
            video.Overview = "Edited";
        }

        host.Save(videos);

        host.AddFile("Trip/IMG_1.jpg");
        foreach (var number in Enumerable.Range(Count + 1, newVideos))
        {
            host.AddFile(string.Create(CultureInfo.InvariantCulture, $"Trip/Day 1/Movie {number} (2000).mkv"), 2048);
        }

        await host.ScanAsync();

        Assert.Equal(host.GetItem<PhotoAlbum>("Trip").Id, host.GetItem<Folder>("Trip/Day 1").ParentId);
        var found = host.GetItems().OfType<Video>().ToList();
        Assert.Equal(Count + newVideos, found.Count);
        Assert.Equal(Count, found.Count(v => v.Overview == "Edited"));
        AssertInLibrary(host, found);
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    private static string[] Movies(string folder, int count = Count)
        => Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"{folder}/Movie {i} (2000).mkv")).ToArray();

    private static IEnumerable<string> Episodes(string series)
        => Enumerable.Range(1, Count).Select(i => string.Create(CultureInfo.InvariantCulture, $"{series}/Season 01/S01E{i:00}.mkv"));

    private static FixtureLibrary CreateLibrary(string[] files) => new("Movies", CollectionType.movies, string.Join('\n', files));

    private static void AssertSmallTransactions(PersistenceHost host)
    {
        var plans = host.Plans.Results.Take(host.Plans.EndOfItems!.Value).Select(r => r.Plan.Operations.Count).ToList();
        Assert.True(plans.Count > 1 && plans.All(c => c <= MaxSaves), string.Join(", ", plans));
    }

    private static void AssertInLibrary(PersistenceHost host, IEnumerable<BaseItem> items)
    {
        var found = host.LibraryManager.GetItemList(new InternalItemsQuery { AncestorIds = [host.LibraryId], Recursive = true })
            .Select(i => i.Id)
            .ToHashSet();
        Assert.All(items, i => Assert.Contains(i.Id, found));
    }
}
