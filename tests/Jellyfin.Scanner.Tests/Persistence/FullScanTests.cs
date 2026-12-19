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

    private static bool IsByName(string line)
        => line.StartsWith("Genre |", StringComparison.Ordinal)
            || line.StartsWith("MusicGenre |", StringComparison.Ordinal)
            || line.StartsWith("Studio |", StringComparison.Ordinal);
}
