using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// A scan of a few paths, which is what the library monitor and a refresh of a folder ask for. It only loads what is around them, but the
/// result has to be the same as after a scan of the library.
/// </summary>
[Collection(ServerHostTests.Name)]
public class TargetedScanTests
{
    private const string Movie = "A (2000)/A (2000).mkv";
    private const string Trailer = "A (2000)/trailers/Teaser.mkv";
    private const string Episode = "Show/Season 1/Show S01E01.mkv";

    /// <summary>
    /// Gets the changes: a name, the type of the library, the files, and what happens to them. A line is a new file, <c>-</c> a deleted one,
    /// and <c>></c> a moved one. The last value is what else is scanned.
    /// </summary>
    public static TheoryData<string, CollectionType?, string, string> Changes => new()
    {
        { "New episode", CollectionType.tvshows, Episode, "Show/Season 1/Show S01E02.mkv" },
        { "New season", CollectionType.tvshows, Episode, "Show/Season 2/Show S02E01.mkv" },
        { "New series", CollectionType.tvshows, Episode, "New/Season 1/New S01E01.mkv\nNew/Season 1/New S01E02.mkv" },
        { "Deleted episode", CollectionType.tvshows, Episode + "\nShow/Season 1/Show S01E02.mkv", "-Show/Season 1/Show S01E02.mkv" },
        { "Deleted series", CollectionType.tvshows, Episode + "\nOther/Season 1/Other S01E01.mkv", "-Show" },
        { "Moved series", CollectionType.tvshows, Episode + "\nOther/Season 1/Other S01E01.mkv", "Show>The Show" },
        { "Moved episode", CollectionType.tvshows, Episode + "\nShow/Season 1/Show S01E02.mkv\nShow/Season 2/Show S02E01.mkv", "Show/Season 1/Show S01E02.mkv>Show/Season 2/Show S02E02.mkv" },
        { "Moved movie", CollectionType.movies, Movie + "\n" + Trailer + "\nB (2000)/B (2000).mkv", "A (2000)>Sub/A (2000)" },
        { "New trailer in a folder", CollectionType.movies, Movie, Trailer },
        { "Movie after its trailer", CollectionType.movies, Trailer, Movie },
        { "Movie after its trailer, with another one", CollectionType.movies, Trailer, Movie + "\nA (2000)/trailers/Second.mkv" },
        { "Movie after its trailer, in a folder", CollectionType.movies, "Sub/" + Trailer + "\nSub/B (2000)/B (2000).mkv", "Sub/" + Movie },
        { "Movie after its trailer, without content type", null, Trailer, Movie },
        { "Movies in one folder after their trailers", CollectionType.movies, "All/trailers/A-trailer.mkv\nAll/trailers/B-trailer.mkv\nAll/C.mkv\nAll/D.mkv", "All/A.mkv" },
        { "Movie in a disc folder after its trailer", CollectionType.movies, Trailer, "A (2000)/VIDEO_TS/VTS_01_1.VOB" },
        { "Series after its trailer", CollectionType.tvshows, "Show/trailers/Teaser.mkv\nOther/Season 1/Other S01E01.mkv", Episode },
        { "Season after its extras", CollectionType.tvshows, "Show/Season 1/featurettes/Making of.mkv\nShow/Season 2/Show S02E01.mkv", Episode },
        { "Replaced movie with a trailer in a folder", CollectionType.movies, Movie + "\n" + Trailer, "-" + Movie + "\nA (2000)/A (2000) 1080p.mkv" },
        { "Deleted movie with a trailer in a folder", CollectionType.movies, Movie + "\n" + Trailer + "\nB (2000)/B (2000).mkv", "-" + Movie },
        { "Deleted trailer", CollectionType.movies, Movie + "\n" + Trailer, "-" + Trailer },
        { "New version", CollectionType.movies, "A (2000)/A (2000) - 720p.mkv", "A (2000)/A (2000) - 1080p.mkv" },
        { "Deleted version", CollectionType.movies, "A (2000)/A (2000) - 720p.mkv\nA (2000)/A (2000) - 1080p.mkv\n" + Trailer, "-A (2000)/A (2000) - 1080p.mkv" },
        { "Deleted first part", CollectionType.movies, "A (2000)/A (2000)-cd1.mkv\nA (2000)/A (2000)-cd2.mkv\n" + Trailer, "-A (2000)/A (2000)-cd1.mkv" },
        { "Movie after its sample", CollectionType.movies, "A (2000)/A (2000)-sample.mkv", Movie },
        { "Second file of an audio book", CollectionType.books, "Author/Book/Book 1.mp3", "Author/Book/Book 2.mp3" },
        { "One file left of an audio book", CollectionType.books, "Author/Book/Book 1.mp3\nAuthor/Book/Book 2.mp3", "-Author/Book/Book 2.mp3" },
        { "New song", CollectionType.music, "Band/Album/1.mp3", "Band/Album/2.mp3" },
        { "Second disc", CollectionType.music, "Band/Album/CD1/1.mp3", "Band/Album/CD2/1.mp3" },
        { "Film in a mixed library", null, "Films/" + Movie + "\n" + Episode, "Films/B (2000)/B (2000).mkv" },
        { "Photo", CollectionType.photos, "Trip/1.jpg", "Trip/2.jpg" }
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task Change_HasTheSameResultAsInALibraryScan(string name, CollectionType? type, string files, string changes)
    {
        Assert.NotEmpty(name);

        var expected = await GetResultAsync(isTargeted: false);
        var actual = await GetResultAsync(isTargeted: true);

        Assert.Empty(expected.Except(actual).Select(l => "Missing: " + l).Concat(actual.Except(expected).Select(l => "Unexpected: " + l)).Order(StringComparer.Ordinal));

        async Task<IReadOnlySet<string>> GetResultAsync(bool isTargeted)
        {
            await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", type, files));
            foreach (var (file, index) in files.Split('\n').Select((f, i) => (f, i)))
            {
                host.AddFile(file, 1000 + index);
            }

            await host.ScanAsync();
            var paths = Apply(host, changes);
            await host.ScanAsync(isTargeted ? new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = paths } : new ScanRequest());

            // Nothing is left to do.
            await host.ScanAsync();
            Assert.Empty(host.Events);
            await using var context = host.CreateDbContext();
            return await DatabaseSnapshot.CreateAsync(context, host.Library);
        }
    }

    /// <summary>
    /// The ID follows from the path, unless another item has it already. That one can be anywhere in the library.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task NewMovieInAnOldPlace_IsNeverMistakenForTheMovedOne()
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Movie + "\nB (2000)/B (2000).mkv"));
        await host.ScanAsync();
        var moved = host.GetItem<Movie>(Movie).Id;
        var paths = Apply(host, "A (2000)>Sub/Moved (2000)");
        await host.ScanAsync(new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = paths });
        Assert.Equal(moved, host.GetItem<Movie>("Sub/Moved (2000)/A (2000).mkv").Id);

        // The server looks the owner of a trailer up by its ID while the trailer is enriched.
        host.AddFile(Movie, 7777);
        host.AddFile(Trailer, 8888);
        await host.ScanAsync(new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [host.GetPath("A (2000)")] });

        var added = host.GetItem<Movie>(Movie);
        Assert.NotEqual(moved, added.Id);
        Assert.Equal(added.Id, host.GetItem<Trailer>(Trailer).OwnerId);
        Assert.Equal(host.GetPath("Sub/Moved (2000)/A (2000).mkv"), host.LibraryManager.GetItemById(moved)!.Path);
        Assert.Equal(added.Path, host.LibraryManager.GetItemById(added.Id)!.Path);
    }

    // The library monitor reports the old and the new path.
    private static List<string> Apply(PersistenceHost host, string changes)
    {
        var paths = new List<string>();
        foreach (var (change, index) in changes.Split('\n').Select((c, i) => (c, i)))
        {
            if (change.Split('>') is [var source, var target])
            {
                host.Move(source, target);
                paths.AddRange([host.GetPath(source), host.GetPath(target)]);
            }
            else if (change.StartsWith('-', StringComparison.Ordinal))
            {
                host.Remove(change[1..]);
                paths.Add(host.GetPath(change[1..]));
            }
            else
            {
                host.AddFile(change, 5000 + index);
                paths.Add(host.GetPath(change));
            }
        }

        return paths;
    }
}
