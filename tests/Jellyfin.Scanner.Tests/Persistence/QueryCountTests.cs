using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Aggregation.Stored;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// A scan loads what it needs together. The number of queries depends on how many subtrees are stored, but not on the number
/// of items in them.
/// </summary>
[Collection(ServerHostTests.Name)]
public class QueryCountTests
{
    [Fact]
    public async Task ChangedEpisode_NeighboursNeedNoQueries()
        => Assert.Equal(await CountAsync(3), await CountAsync(30));

    [Fact]
    public async Task ChangedSeasons_AreLoadedTogether()
        => AssertNoneGrows(await CountSeasonsAsync(2, ScanMode.ScanChanged), await CountSeasonsAsync(8, ScanMode.ScanChanged));

    [Fact]
    public async Task ChangedAlbums_AreLoadedTogether()
        => AssertNoneGrows(await CountAlbumsAsync(2), await CountAlbumsAsync(8));

    [Fact]
    public async Task FullScan_LoadsItemsTogether()
        => AssertNoneGrows(await CountSeasonsAsync(2, ScanMode.ScanAll), await CountSeasonsAsync(8, ScanMode.ScanAll));

    // It has all folders and files, so loading it takes longer the larger a library is.
    [Theory]
    [InlineData(CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv", "Show/Season 1/Show S01E02.mkv")]
    [InlineData(CollectionType.movies, "Alien (1979)/Alien (1979).mkv", "Heat (1995)/Heat (1995).mkv")]
    [InlineData(CollectionType.music, "Artist/Album/01 One.mp3", "Artist/Album/02 Two.mp3")]
    [InlineData(null, "Show/Season 1/Show S01E01.mkv", "Heat (1995)/Heat (1995).mkv")]
    public async Task LibraryStructure_IsOnlyLoadedForChanges(CollectionType? type, string file, string newFile)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", type, file));
        await host.ScanAsync();

        host.Queries.Clear();
        var index = host.GetService<IKnownItemIndex>();
        Assert.NotEmpty(index.GetFolders(host.LibraryId));
        Assert.NotEmpty(index.GetFiles(host.LibraryId, null));
        var structure = host.Queries.Queries.ToHashSet(StringComparer.Ordinal);

        await host.ScanAsync();
        Assert.DoesNotContain(host.Queries.Queries, structure.Contains);

        host.AddFile(newFile);
        await host.ScanAsync();
        Assert.Contains(host.Queries.Queries, structure.Contains);
    }

    private static void AssertNoneGrows(Dictionary<string, int> few, Dictionary<string, int> many)
    {
        var growing = many.Where(q => q.Value > few.GetValueOrDefault(q.Key, 1)).Select(q => $"{few.GetValueOrDefault(q.Key)} to {q.Value}: {Shorten(q.Key)}");
        var message = string.Join(Environment.NewLine, growing);
        Assert.True(message.Length == 0, message);
    }

    private static string Shorten(string query)
        => query.IndexOf("WHERE", StringComparison.Ordinal) is > 0 and var index ? query[index..Math.Min(query.Length, index + 300)].ReplaceLineEndings(" ") : query;

    private static async Task<int> CountAsync(int episodes)
    {
        await using var host = await CreateShowAsync(1, episodes);
        host.AddFile("Show/Season 1/Show S01E99.mkv");
        host.Remove("Show/Season 1/Show S01E01.mkv");
        await host.ScanAsync();
        return host.Queries.Queries.Count;
    }

    private static async Task<Dictionary<string, int>> CountSeasonsAsync(int seasons, ScanMode mode)
    {
        await using var host = await CreateShowAsync(seasons, 2);
        for (var i = 1; i <= seasons; i++)
        {
            host.AddFile($"Show/Season {i}/Show S{i:00}E99.mkv");
            host.Remove($"Show/Season {i}/Show S{i:00}E01.mkv");
        }

        await host.ScanAsync(mode);
        Assert.Equal(seasons * 2, host.GetItems().OfType<Episode>().Count());
        return host.Queries.CountByText();
    }

    private static async Task<Dictionary<string, int>> CountAlbumsAsync(int albums)
    {
        var files = Enumerable.Range(1, albums).SelectMany(a => new[] { $"Artist/Album {a}/01 One.mp3", $"Artist/Album {a}/02 Two.mp3" });
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Music", CollectionType.music, string.Join("\n", files)));
        await host.ScanAsync();
        for (var i = 1; i <= albums; i++)
        {
            host.AddFile($"Artist/Album {i}/03 Three.mp3");
        }

        await host.ScanAsync();
        return host.Queries.CountByText();
    }

    private static async Task<PersistenceHost> CreateShowAsync(int seasons, int episodes)
    {
        var files = Enumerable.Range(1, seasons).SelectMany(s => Enumerable.Range(1, episodes).Select(e => $"Show/Season {s}/Show S{s:00}E{e:00}.mkv"));
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Shows", CollectionType.tvshows, string.Join("\n", files)));
        await host.ScanAsync();
        return host;
    }
}
