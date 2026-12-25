using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// Scans whole libraries, and looks at what is in the database afterwards.
/// </summary>
[Collection(ServerHostTests.Name)]
public class FullScanTests
{
    public static TheoryData<string> LibraryNames => [.. FixtureLibrary.All.Select(l => l.Name)];

    [Theory]
    [MemberData(nameof(LibraryNames))]
    public async Task NewLibrary_IsStored(string libraryName)
    {
        var library = FixtureLibrary.All.Single(l => l.Name == libraryName);
        await using var host = await PersistenceHost.CreateAsync(library);

        await host.ScanAsync();

        Assert.Equal(library.ExpectedItems.Order(StringComparer.Ordinal), host.GetSnapshot().Where(i => !IsByName(i)));
    }

    [Theory]
    [MemberData(nameof(LibraryNames))]
    public async Task NewLibrary_SecondScan_ChangesNothing(string libraryName)
    {
        await using var host = await PersistenceHost.CreateAsync(FixtureLibrary.All.Single(l => l.Name == libraryName));
        await host.ScanAsync();

        var result = Assert.Single(await host.ScanAsync());

        Assert.True(result.Plan.IsEmpty, string.Join('\n', result.Plan.Operations.Select(o => $"{o.Kind} {o.Item}")));
        Assert.Empty(host.Events);
    }

    [Theory]
    [MemberData(nameof(LibraryNames))]
    public async Task FullScan_ChangesNothing(string libraryName)
    {
        await using var host = await PersistenceHost.CreateAsync(FixtureLibrary.All.Single(l => l.Name == libraryName));
        await host.ScanAsync();
        var before = host.GetSnapshot();

        var result = (await host.ScanAsync(ScanMode.ScanAll))[0];

        Assert.Equal(before, host.GetSnapshot());
        Assert.DoesNotContain(result.Plan.Operations, o => o.Kind != PersistenceOperationKind.Update);
    }

    /// <summary>
    /// It does not matter whether files are there from the start or added later, down to the last column.
    /// </summary>
    /// <param name="libraryName">The name of the library.</param>
    /// <returns>A task.</returns>
    [Theory]
    [MemberData(nameof(LibraryNames))]
    public async Task AddedFiles_LeaveTheSameAsANewLibrary(string libraryName)
    {
        var library = FixtureLibrary.All.Single(l => l.Name == libraryName);
        var added = GetSomeFiles(library);

        var expected = await ScanAsync(library);
        var actual = await ScanAsync(library, host => added.ForEach(host.Remove), host => added.ForEach(f => host.AddFile(f)));

        AssertSame(expected, actual);
    }

    [Theory]
    [MemberData(nameof(LibraryNames))]
    public async Task RemovedFiles_LeaveTheSameAsALibraryWithoutThem(string libraryName)
    {
        var library = FixtureLibrary.All.Single(l => l.Name == libraryName);
        var removed = GetSomeFiles(library);

        var expected = await ScanAsync(library, host => Remove(host, library, removed));
        var actual = await ScanAsync(library, _ => { }, host => Remove(host, library, removed));

        AssertSame(expected, actual);
    }

    [Fact]
    public async Task NewEpisode_LeavesTheSeriesInItsLibrary()
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Shows", CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv", "Show/Season 2/Show S02E01.mkv"));
        await host.ScanAsync();
        var series = host.GetItem<Series>("Show");
        var expected = GetAncestorIds(host, series.Id);
        Assert.Contains(host.LibraryId, expected);

        // The series is stored again because of the newer date, but its season is not.
        host.AddFile("Show/Season 1/Show S01E02.mkv");
        host.FileSystem.GetFileInfo(host.GetPath("Show/Season 1/Show S01E02.mkv")).CreationTimeUtc = DateTime.UtcNow.AddDays(1);
        await host.ScanAsync();

        Assert.Equal(expected, GetAncestorIds(host, series.Id));
        Assert.Equal(
            GetAncestorIds(host, host.GetItem<Episode>("Show/Season 1/Show S01E01.mkv").Id),
            GetAncestorIds(host, host.GetItem<Episode>("Show/Season 1/Show S01E02.mkv").Id));
    }

    [Fact]
    public async Task SecondChapter_MovesTheFirstOneIntoTheBook()
    {
        const string First = "Author/Book/Book - Chapter 01.mp3";
        const string Second = "Author/Book/Book - Chapter 02.mp3";
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Books", CollectionType.books, First));
        await host.ScanAsync();
        var first = host.GetItem<AudioBook>(First);
        Assert.Equal("Book", first.Name);
        await host.SetPlayedAsync(first);

        host.AddFile(Second);
        await host.ScanAsync();

        var moved = host.GetItem<AudioBook>(First);
        Assert.Equal((first.Id, "Book - Chapter 01", (int?)1), (moved.Id, moved.Name, moved.IndexNumber));
        Assert.Equal(host.GetItem<AudioBook>(Second).ParentId, moved.ParentId);
        Assert.True(host.IsPlayed(moved));

        // A name from somewhere else stays.
        moved.Name = "The Beginning";
        host.Save(moved);
        host.Remove(Second);
        await host.ScanAsync();

        Assert.Equal((first.ParentId, "The Beginning"), (host.GetItem<AudioBook>(First).ParentId, host.GetItem<AudioBook>(First).Name));
        Assert.DoesNotContain(host.GetItems(), i => i.Path == host.GetPath("Author/Book"));
    }

    // Some of everything: media, metadata files, whole folders and parts of folders.
    private static List<string> GetSomeFiles(FixtureLibrary library) => library.Files.Where((_, i) => i % 3 == 1).ToList();

    // With the folders that have nothing in them any more. A container whose folder still has something in it would stay.
    private static void Remove(PersistenceHost host, FixtureLibrary library, List<string> files)
    {
        files.ForEach(host.Remove);
        var left = library.Files.Except(files).ToList();
        foreach (var file in files)
        {
            for (var i = file.LastIndexOf('/', StringComparison.Ordinal); i > 0 && !left.Exists(f => f.StartsWith(file[..(i + 1)], StringComparison.Ordinal)); i = file.LastIndexOf('/', i - 1, StringComparison.Ordinal))
            {
                host.Remove(file[..i]);
            }
        }
    }

    private static async Task<IReadOnlySet<string>> ScanAsync(FixtureLibrary library, params Action<PersistenceHost>[] changes)
    {
        await using var host = await PersistenceHost.CreateAsync(library);
        if (changes.Length == 0)
        {
            await host.ScanAsync();
        }

        foreach (var change in changes)
        {
            change(host);
            await host.ScanAsync();
        }

        await using var context = host.CreateDbContext();
        return await DatabaseSnapshot.CreateAsync(context, library);
    }

    private static void AssertSame(IReadOnlySet<string> expected, IReadOnlySet<string> actual)
    {
        var differences = expected.Except(actual).Select(l => "- " + l).Concat(actual.Except(expected).Select(l => "+ " + l)).OrderBy(l => l[2..], StringComparer.Ordinal);
        Assert.True(!differences.Any(), string.Join('\n', differences));
    }

    private static Guid[] GetAncestorIds(PersistenceHost host, Guid itemId)
    {
        using var context = host.CreateDbContext();
        return [.. context.AncestorIds.Where(a => a.ItemId.Equals(itemId)).Select(a => a.ParentItemId).Order()];
    }

    private static bool IsByName(string line)
        => line.StartsWith("Genre |", StringComparison.Ordinal)
            || line.StartsWith("MusicGenre |", StringComparison.Ordinal)
            || line.StartsWith("Studio |", StringComparison.Ordinal);
}
