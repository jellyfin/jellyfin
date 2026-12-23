using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// Listing a folder is slow on a network share, so the stages share what they have found in it.
/// </summary>
[Collection(ServerHostTests.Name)]
public class FolderListingTests
{
    [Theory]
    [InlineData(CollectionType.tvshows, "Show/Season 1/Show S01E{0:00}.mkv")]
    [InlineData(CollectionType.movies, "Movie {0} (1999)/Movie {0} (1999).mkv")]
    [InlineData(CollectionType.music, "Artist/Album {0}/01 One.mp3")]
    [InlineData(null, "Movie {0} (1999)/Movie {0} (1999).mkv")]
    public async Task FirstScan_ListsEachFolderOnce(CollectionType? type, string pattern)
    {
        var files = Enumerable.Range(1, 20).Select(i => string.Format(null, pattern, i));
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", type, string.Join("\n", files)));
        var listed = new ConcurrentQueue<string>();
        host.FileSystem.Listing = listed.Enqueue;

        await host.ScanAsync();

        var root = host.GetPath(string.Empty).TrimEnd('/');
        var counts = listed.Where(f => f.StartsWith(root + "/", StringComparison.Ordinal)).CountBy(f => f).ToList();
        Assert.NotEmpty(counts);
        Assert.All(counts, f => Assert.Equal(1, f.Value));
    }

    [Theory]
    [InlineData(ScanMode.Incremental)]
    [InlineData(ScanMode.Full)]
    public async Task FolderThatDisappearsDuringTheScan_KeepsItsItems(ScanMode mode)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Shows", CollectionType.tvshows, "A/Season 1/A S01E01.mkv\nB/Season 1/B S01E01.mkv"));
        await host.ScanAsync();

        var season = host.GetPath("B/Season 1");
        host.FileSystem.Listing = path =>
        {
            if (path == season)
            {
                host.FileSystem.Listing = null;
                host.Remove("B/Season 1");
            }
        };

        // It logs that it cannot read the folder, which the host does not allow.
        var result = await host.Scanner.RunAsync(new ScanRequest { Mode = mode }, null, CancellationToken.None);

        Assert.Equal(ScanStatus.Completed, result.Status);
        Assert.Null(host.FileSystem.Listing);
        Assert.Equal(2, host.GetItems().OfType<Episode>().Count());
    }
}
