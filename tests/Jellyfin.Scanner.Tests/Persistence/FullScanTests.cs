using System;
using System.Globalization;
using System.Linq;
using System.Threading;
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
/// Compares what the new scanner leaves in the database with what the legacy scanner does.
/// </summary>
[Collection(LegacyScannerTests.Name)]
public class FullScanTests
{
    public static TheoryData<string> LibraryNames => [.. FixtureLibrary.All.Select(l => l.Name)];

    [Theory]
    [MemberData(nameof(LibraryNames))]
    public async Task NewLibrary_IsStoredLikeByLegacyScanner(string libraryName)
    {
        var library = FixtureLibrary.All.Single(l => l.Name == libraryName);
        await using var host = await PersistenceHost.CreateAsync(library);

        await host.ScanAsync();

        // The folder has no media in it, and the new scanner starts with the media. The legacy scanner does not number the
        // chapters of an audiobook, and copies the genres of a movie to its extras before the movie has any.
        var expected = library.ExpectedItems
            .Where(i => !i.StartsWith("Folder | Path: Partial Download", StringComparison.Ordinal))
            .Select(i => i.StartsWith("AudioBook", StringComparison.Ordinal) && i.Contains("Chapter 0", StringComparison.Ordinal) ? $"{i} | Index: {(i.Contains("Chapter 01", StringComparison.Ordinal) ? 1 : 2)}" : i)
            .Select(i => i.Contains("| Extra:", StringComparison.Ordinal) && i.Contains("Inception", StringComparison.Ordinal) ? i + " | Genres: Science Fiction | Studios: Fixture Studios" : i)
            .Select(i => i.Contains("| Extra:", StringComparison.Ordinal) && i.Contains("Breaking Bad", StringComparison.Ordinal) ? i + " | Genres: Drama | Studios: AMC" : i);
        Assert.Equal(expected.Order(StringComparer.Ordinal), host.GetSnapshot().Where(i => !IsByName(i)));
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

        var result = (await host.ScanAsync(ScanMode.Full))[0];

        Assert.Equal(before, host.GetSnapshot());
        Assert.DoesNotContain(result.Plan.Operations, o => o.Kind != PersistenceOperationKind.Update);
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
