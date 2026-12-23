using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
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
    [InlineData(CollectionType.movies, "Movie {0} (1999)/VIDEO_TS/VTS_01_1.VOB")]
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

    // Nearly every scan is one of these. All it needs to know about folders, images and photos is in the listings.
    [Theory]
    [InlineData(CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv", "Show/Season 2/Show S02E01.mkv", "Show/season02-poster.jpg", "Show/poster.jpg", "Show/Season 1/poster.jpg", "Other/Other S01E01.mkv")]
    [InlineData(CollectionType.music, "Artist/One/01 One.mp3", "Artist/Two/01 Two.mp3", "Artist/One/cover.jpg", "Artist/folder.jpg")]
    [InlineData(CollectionType.movies, "Heat (1995)/Heat (1995).mkv", "Heat (1995)/poster.jpg", "Up (2009)/VIDEO_TS/VTS_01_1.VOB", "Set [boxset]/Alien (1979)/Alien (1979).mkv", "Set [boxset]/poster.jpg")]
    [InlineData(CollectionType.homevideos, "Trip/Beach.jpg", "Trip/Hotel.jpg")]
    [InlineData(null, "Show/Season 1/Show S01E01.mkv", "Show/poster.jpg", "Films/Heat (1995)/Heat (1995).mkv")]
    public async Task UnchangedScan_OnlyListsEachFolderOnce(CollectionType? type, params string[] files)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", type, string.Join('\n', files)));
        await host.ScanAsync();

        // An image can be in the folder of its item or in the one above. That of a photo is the photo itself.
        var images = files.Where(f => f.EndsWith(".jpg", StringComparison.Ordinal)).Select(host.GetPath).ToList();
        var items = host.GetItems().Where(i => i.Path is not null).ToList();
        foreach (var item in items)
        {
            item.ImageInfos = images
                .Where(i => i == item.Path || (item is Folder or Movie && GetFolder(i) == item.ContainingFolderPath) || (item is Season && GetFolder(i) == GetFolder(item.Path)))
                .Select(i => new ItemImageInfo { Path = i, Type = ImageType.Backdrop, DateModified = InMemoryFileSystem.Timestamp })
                .ToArray();
        }

        host.Save([.. items]);
        Assert.Equal(images.Order(), items.SelectMany(i => i.ImageInfos).Select(i => i.Path).Distinct().Order());

        var root = host.GetPath(string.Empty).TrimEnd('/');
        var folders = host.FileSystem.DirectoryPaths.Where(p => p.StartsWith(root + "/", StringComparison.Ordinal)).ToList();
        var known = folders.Concat(files.Select(host.GetPath)).ToHashSet(StringComparer.Ordinal);
        var (listed, isChecked) = (new ConcurrentQueue<string>(), new ConcurrentQueue<string>());
        host.FileSystem.Listing = listed.Enqueue;
        host.FileSystem.Checking = isChecked.Enqueue;

        Assert.True((await host.ScanAsync())[0].Plan.IsEmpty);
        Assert.Equal(folders.Order(), listed.Where(known.Contains).Order());
        Assert.DoesNotContain(isChecked, known.Contains);

        static string? GetFolder(string path) => Path.GetDirectoryName(path);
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
