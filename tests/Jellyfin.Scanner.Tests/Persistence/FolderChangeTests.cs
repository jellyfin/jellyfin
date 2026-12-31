using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Identification;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// A file that comes or goes can turn the folders above it into something else. The files in them that did not change have to follow.
/// </summary>
[Collection(ServerHostTests.Name)]
public class FolderChangeTests
{
    /// <summary>
    /// Gets a library, its files, and the change: <c>+</c> for a new file, <c>-</c> for a deleted one.
    /// </summary>
    public static TheoryData<CollectionType?, string, string> Changes { get; } = new()
    {
        { CollectionType.music, "Artist/song.mp3", "+Artist/Album/1.mp3" },
        { CollectionType.music, "Artist/song.mp3 | Artist/Album/1.mp3", "-Artist/Album/1.mp3" },
        { CollectionType.music, "Artist/CD1/1.mp3 | Artist/CD2/1.mp3", "+Artist/Bonus/1.mp3" },
        { CollectionType.music, "Artist/CD1/1.mp3 | Artist/CD2/1.mp3 | Artist/Bonus/1.mp3", "-Artist/Bonus/1.mp3" },
        { CollectionType.music, "Artist/Album/CD1/1.mp3 | Artist/Album/CD2/1.mp3", "+Artist/Album/Bonus/1.mp3" },
        { CollectionType.music, "Artist/1.mp3", "+Artist/artist.nfo" },
        { CollectionType.movies, "A/A.mkv", "+A/Second/B.mkv" },
        { CollectionType.movies, "A/A.mkv | A/Second/B.mkv", "-A/Second/B.mkv" },
        { CollectionType.movies, "A/A.mkv | A/Subtitles/A.srt", "+A/Second/B.mkv" },
        { CollectionType.movies, "A/A.mkv | A/Subtitles/A.srt | A/Second/B.mkv", "-A/Second/B.mkv" },
        { CollectionType.movies, "A/A.mkv | A/Subtitles/A.srt", "+A/Deep/Second/B.mkv" },
        { CollectionType.homevideos, "A/a.mp4", "+A/B/b.mp4" },
        { CollectionType.homevideos, "A/a.mp4", "+A/IMG_1.jpg" },
        { CollectionType.homevideos, "A/a.mp4 | A/IMG_1.jpg", "-A/IMG_1.jpg" },
        { CollectionType.homevideos, "A/a.mp4 | A/b.mp4", "+A/IMG_1.jpg" },
        { CollectionType.homevideos, "A/a.mp4 | A/b.mp4 | A/IMG_1.jpg", "-A/IMG_1.jpg" },
        { CollectionType.musicvideos, "Artist/a.mp4", "+Artist/B/b.mp4" },
        { null, "Show/B.mkv", "+Show/Season 1/Show S01E01.mkv" },
        { null, "Show/B.mkv | Show/Season 1/Show S01E01.mkv", "-Show/Season 1/Show S01E01.mkv" },
        { null, "Show/Part/B.mkv", "+Show/tvshow.nfo" },
        { null, "Show/Old/Show S01E01.mkv", "+Show/Season 2/Show S02E01.mkv" },
        { null, "Show S01E01.mkv", "+Show/Season 1/Show S01E02.mkv" },
        { null, "Show S01E01.mkv | Show/Season 1/Show S01E02.mkv", "-Show/Season 1/Show S01E02.mkv" },
        { CollectionType.tvshows, "Show/Show S01E01.mkv", "+Show/Season 2/Show S02E01.mkv" },
        { CollectionType.tvshows, "Show/Show S01E01.mkv", "+Show/Season 1/Show S01E02.mkv" },
        { CollectionType.tvshows, "Show/Show S01E01.mkv | Show/Season 1/Show S01E02.mkv", "-Show/Season 1/Show S01E02.mkv" },
        { CollectionType.tvshows, "Show/Extras 1/Show S01E01.mkv", "+Show/Extras 1/season.nfo" },
        { CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv | Show/Show S00E01.mkv", "+Show/extras/B.mkv" },
        { CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv | Show/Show S00E01.mkv | Show/extras/B.mkv", "-Show/extras/B.mkv" },
        { CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv | Show/Show S00E01.mkv | Show/extras/B.mkv", "+Show/Specials/Show S00E02.mkv" },
        { null, "Show/B.mkv | Show/trailers/T.mkv", "+Show/Season 1/Show S01E01.mkv" },
        { null, "Show/B.mkv | Show/trailers/T.mkv | Show/Season 1/Show S01E01.mkv", "-Show/Season 1/Show S01E01.mkv" },
        { CollectionType.movies, "A/A.mkv | A/trailers/T.mkv", "+A/Second/B.mkv" },
        { CollectionType.books, "Author/Book.epub", "+Author/Other/Second.epub" },
        { CollectionType.books, "Author/Book.epub | Author/data/notes.txt", "+Author/Second/B.epub" },
        { CollectionType.books, "Author/Book.epub | Author/data/notes.txt | Author/Second/B.epub", "-Author/Second/B.epub" },
        { CollectionType.books, "Author/Book.epub | Author/data/notes.txt", "+Author/Deep/Second/B.epub" },
        { CollectionType.books, "Author/Book.epub | Author/data/notes.txt | Author/Deep/Second/B.epub", "-Author/Deep/Second/B.epub" },
        { CollectionType.books, "Author/Book.mp3 | Author/data/notes.txt | Author/Deep/Second/B.epub", "-Author/Deep/Second/B.epub" },
        { CollectionType.books, "Author/Book.epub", "+Author/data/notes.txt" },
        { CollectionType.books, "Author/Book/a.mp3", "+Author/Book/Part/b.mp3" },
        { CollectionType.books, "King/King - Carrie.m4b", "+King/King - It.m4b" },
        { CollectionType.books, "King/King - Carrie.m4b | King/King - It.m4b", "-King/King - It.m4b" },
        { CollectionType.books, "King/King.m4b", "+King/King.cue" },
        { CollectionType.books, "King/King.m4b | King/King.cue", "-King/King.cue" },

        // The folder between the files and the one that changes stays what it is.
        { CollectionType.homevideos, "A/B/b.mp4 | A/B/c.mp4", "+A/IMG_1.jpg" },
        { CollectionType.homevideos, "A/B/b.mp4 | A/B/c.mp4 | A/IMG_1.jpg", "-A/IMG_1.jpg" },
        { CollectionType.homevideos, "A/B/C/b.mp4 | A/B/C/c.mp4", "+A/IMG_1.jpg" },
        { CollectionType.homevideos, "A/B/b.mp4 | A/B/b.srt | A/B/c.mp4 | A/B/trailers/T.mkv", "+A/IMG_1.jpg" },
        { CollectionType.homevideos, "A/B/b.jpg", "+A/IMG_1.jpg" },
        { CollectionType.music, "Rock/Abba/Gold/1.mp3 | Rock/Abba/Gold/2.mp3", "+Rock/Best of/1.mp3" },
        { CollectionType.music, "Rock/Abba/Gold/1.mp3 | Rock/Abba/Gold/2.mp3 | Rock/Best of/1.mp3", "-Rock/Best of/1.mp3" },
        { null, "Shows/Dark/Season 1/Dark S01E01.mkv | Shows/Dark/Season 1/Dark S01E02.mkv", "+Shows/tvshow.nfo" },
        { null, "Shows/Dark/Season 1/Dark S01E01.mkv | Shows/Dark/Season 1/Dark S01E02.mkv", "+Shows/Season 1/Shows S01E01.mkv" },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task UnchangedFiles_FollowTheirFolder(CollectionType? type, string files, string change)
    {
        var before = files.Split(" | ");
        var changed = change[1..];
        await using var expected = await CreateAsync(type, change[0] == '+' ? [.. before, changed] : before.Where(f => f != changed));
        await using var host = await CreateAsync(type, before);
        var ids = host.GetItems().Where(i => !i.IsFolder).Select(i => (i.GetType(), i.Path, i.Id)).ToHashSet();

        Change(host, change);
        await host.ScanAsync();

        Assert.Equal(Describe(expected), Describe(host));
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
        Assert.Empty(host.Errors);
        Assert.All(host.GetItems().Where(i => ids.Any(o => o.Item1 == i.GetType() && o.Path == i.Path)), i => Assert.Contains((i.GetType(), i.Path, i.Id), ids));
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task UnchangedFiles_FollowTheirFolder_InATargetedScan(CollectionType? type, string files, string change)
    {
        var before = files.Split(" | ");
        var changed = change[1..];
        await using var expected = await CreateAsync(type, change[0] == '+' ? [.. before, changed] : before.Where(f => f != changed));
        await using var host = await CreateAsync(type, before);

        Change(host, change);
        await host.ScanAsync(new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [host.GetPath(changed)] });

        Assert.Equal(Describe(expected), Describe(host));
        Assert.Empty(host.Errors);
    }

    // The new file in the inner folder puts that one into the item that the outer folder has become. The old item of the outer folder is deleted
    // with everything that is still said to be in it. Every string after the first one is a scan.
    [Theory]
    [InlineData(CollectionType.homevideos, "Trip/Day 1/a.mp4 | Trip/Day 1/b.mp4", "Trip/IMG_1.jpg")]
    [InlineData(CollectionType.homevideos, "Trip/Day 1/a.mp4 | Trip/Day 1/b.mp4 | Trip/Day 2/Night/d.mp4 | Trip/Day 2/Night/e.mp4", "Trip/IMG_1.jpg")]
    [InlineData(CollectionType.music, "Rock/Abba/Gold/1.mp3 | Rock/Abba/Gold/2.mp3", "Rock/Best of/1.mp3")]
    [InlineData(CollectionType.homevideos, "Trip/Day 1/a.mp4 | Trip/Day 1/b.mp4", "Trip/IMG_1.jpg | Trip/Day 1/c.mp4")]
    [InlineData(CollectionType.homevideos, "Trip/Day 1/a.mp4 | Trip/Day 1/b.mp4", "Trip/IMG_1.jpg", "Trip/Day 1/c.mp4")]
    [InlineData(CollectionType.homevideos, "Trip/Day 1/a.mp4 | Trip/Day 1/b.mp4 | Trip/Day 1/Night/d.mp4 | Trip/Day 1/Night/e.mp4", "Trip/IMG_1.jpg | Trip/Day 1/c.mp4")]
    [InlineData(CollectionType.homevideos, "Trip/Day 1/a.mp4 | Trip/Day 1/b.mp4 | Trip/Day 2/d.mp4 | Trip/Day 2/e.mp4", "Trip/IMG_1.jpg", "Trip/Day 1/c.mp4", "Trip/Day 2/f.mp4")]
    [InlineData(CollectionType.music, "Rock/Abba/Gold/1.mp3 | Rock/Abba/Gold/2.mp3", "Rock/Best of/1.mp3 | Rock/Abba/Gold/3.mp3")]
    [InlineData(CollectionType.music, "Rock/Abba/Gold/1.mp3 | Rock/Abba/Gold/2.mp3", "Rock/Best of/1.mp3", "Rock/Abba/Gold/3.mp3")]
    public async Task UnchangedFiles_StayWithTheirFolder_IfItIsPutIntoAnotherItem(CollectionType type, string files, params string[] scans)
    {
        var before = files.Split(" | ");
        await using var expected = await CreateAsync(type, [.. before, .. scans.SelectMany(s => s.Split(" | "))]);
        await using var host = await CreateAsync(type, before);
        var items = before.Select(f => host.GetItems().Single(i => i.Path == host.GetPath(f))).ToList();
        items.ForEach(i => i.Overview = "Edited");
        host.Save(items.ToArray());
        host.Save(new Playlist { Id = Guid.NewGuid(), Name = "List", LinkedChildren = items.Select(LinkedChild.Create).ToArray() });

        foreach (var added in scans)
        {
            foreach (var file in added.Split(" | "))
            {
                host.AddFile(file, 5000 + file.Length);
            }

            await host.ScanAsync();
        }

        Assert.Equal(Describe(expected), Describe(host));
        Assert.Equal(DescribeLinks(expected), DescribeLinks(host));
        Assert.All(items, i => Assert.Equal("Edited", host.GetItems().Single(f => f.Id.Equals(i.Id)).Overview));
        Assert.Equal(items.Select(i => i.Id), host.GetItems().OfType<Playlist>().Single().LinkedChildren.Select(l => l.ItemId!.Value));
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
        Assert.Empty(host.Errors);
    }

    // Reading the files again would take long, and what a user has edited would be replaced with what is in them.
    [Fact]
    public async Task UnchangedFiles_AreNotReadAgain_IfOnlyTheirFolderIsPutIntoAnotherItem()
    {
        string[] songs = ["Rock/Abba/Gold/1.mp3", "Rock/Abba/Gold/2.mp3"];
        await using var host = await CreateAsync(CollectionType.music, songs);
        foreach (var song in songs)
        {
            host.Songs[host.GetPath(song)] = Id3Tag.Create(("TIT2", "From the tags"), ("TALB", "Gold"), ("TPE1", "Abba"));
            var item = host.GetItem<Audio>(song);
            item.Name = "Edited";
            host.Save(item);
        }

        host.OpenedSongs.Clear();
        host.Plans.Clear();
        host.AddFile("Rock/Best of/1.mp3", 4321);
        await host.ScanAsync();

        var paths = songs.Select(host.GetPath).ToList();
        Assert.IsType<MusicArtist>(Assert.Single(host.GetItems(), i => i.Path == host.GetPath("Rock")));
        Assert.Empty(host.OpenedSongs.Intersect(paths));
        Assert.DoesNotContain(host.Plans.Results.SelectMany(r => r.Plan.Operations), o => paths.Contains(o.Item!.Path));
        Assert.All(songs, s => Assert.Equal("Edited", host.GetItem<Audio>(s).Name));
    }

    private static void Change(PersistenceHost host, string change)
    {
        if (change[0] == '+')
        {
            Add(host, change[1..], 4321);
            if (change.EndsWith(".nfo", StringComparison.Ordinal))
            {
                host.FileSystem.AddFile(host.GetPath(change[1..]), 100, DateTime.UtcNow.AddMinutes(1));
            }
        }
        else
        {
            host.Remove(change[1..]);
            var folder = Path.GetDirectoryName(host.GetPath(change[1..]))!;
            if (!host.FileSystem.GetFileSystemEntryPaths(folder).Any())
            {
                host.FileSystem.Remove(folder);
            }
        }
    }

    private static void Add(PersistenceHost host, string file, long length)
    {
        if (file.EndsWith(".nfo", StringComparison.Ordinal))
        {
            host.AddText(file, $"<{Path.GetFileNameWithoutExtension(file)}></{Path.GetFileNameWithoutExtension(file)}>");
        }
        else
        {
            host.AddFile(file, length);
        }
    }

    private static List<string> Describe(PersistenceHost host)
    {
        var items = host.GetItems().Where(i => i.Path is not null || i is Series or Season).ToList();
        return items.Select(i => $"{GetName(i)} in {GetName(items.Find(p => p.Id.Equals(i.ParentId)))}{(i.ExtraType is null ? null : $" for {GetName(items.Find(o => o.Id.Equals(i.OwnerId)))}")}{(i is Episode e ? $" of {GetName(items.Find(s => s.Id.Equals(e.SeriesId)))}, {GetName(items.Find(s => s.Id.Equals(e.SeasonId)))}" : null)}{(i.IsInMixedFolder ? ", mixed" : null)}")
            .Order(StringComparer.Ordinal)
            .ToList();

        string? GetName(BaseItem? item) => item is null ? null : $"{item.GetType().Name} {item.Path?[host.Library.RootPath.Length..] ?? item.Name}";
    }

    // What is deleted together with what.
    private static List<string> DescribeLinks(PersistenceHost host)
    {
        using var context = host.CreateDbContext();
        return context.AncestorIds
            .Where(a => a.Item.Path != null)
            .Select(a => new { a.Item.Path, a.Item.Type, OuterPath = a.ParentItem.Path, OuterType = a.ParentItem.Type })
            .AsEnumerable()
            .Select(a => $"{a.Type} {a.Path} in {a.OuterType} {a.OuterPath}")
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static async Task<PersistenceHost> CreateAsync(CollectionType? type, IEnumerable<string> files)
    {
        var list = files.ToList();
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", type, string.Join('\n', list)));
        foreach (var (file, index) in list.Select((f, i) => (f, i)))
        {
            Add(host, file, 1000 + index);
        }

        await host.ScanAsync();
        return host;
    }
}
