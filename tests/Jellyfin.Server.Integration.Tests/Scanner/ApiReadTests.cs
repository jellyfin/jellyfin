using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Scanner;

/// <summary>
/// Reads libraries that the new scanner has stored through the API, as clients do.
/// </summary>
public sealed class ApiReadTests : IClassFixture<ScannedServer>
{
    private readonly ScannedServer _server;

    public ApiReadTests(ScannedServer server)
    {
        _server = server;
    }

    [Fact]
    public void Scan_FindsEverything()
    {
        Assert.Equal((ScanStatus.Completed, null), (_server.Result.Status, _server.Result.Error));
        Assert.Equal(10, _server.Result.FilesScanned);

        // There is nothing to probe, and no ffprobe to do it.
        Assert.All(_server.Errors, e => Assert.Contains("Error in Probe Provider", e, StringComparison.Ordinal));
    }

    [Fact]
    public async Task UserViews_ShowTheLibraries()
    {
        var views = await GetItemsAsync("UserViews?userId={0}");

        Assert.Equal(
            [("Movies", CollectionType.movies), ("Music", CollectionType.music), ("Shows", CollectionType.tvshows)],
            views.Select(v => (v.Name, v.CollectionType)).Order().Select(v => (v.Name, v.CollectionType!.Value)));
    }

    [Theory]
    [InlineData("Movies", "", "Alien (1979)|Brazil (1985)")]
    [InlineData("Shows", "", "Farscape|Firefly")]
    [InlineData("Music", "", "Band")]
    [InlineData("Movies", "&recursive=true&includeItemTypes=Movie&sortBy=SortName", "Alien (1979)|Brazil (1985)")]
    [InlineData("Movies", "&recursive=true&includeItemTypes=Movie&years=1985", "Brazil (1985)")]
    [InlineData("Movies", "&recursive=true&includeItemTypes=Episode", "")]
    [InlineData("Shows", "&recursive=true&includeItemTypes=Episode", "Farscape S01E01|Firefly S01E01|Firefly S01E02|Firefly S02E01")]
    [InlineData("Shows", "&recursive=true&includeItemTypes=Season", "Season 1|Season 1|Season 2")]
    [InlineData("Music", "&recursive=true&includeItemTypes=Audio", "01 - One|02 - Two")]
    [InlineData("Music", "&recursive=true&includeItemTypes=MusicAlbum", "First Album")]
    public async Task Items_OfALibrary(string library, string filter, string expectedNames)
    {
        var view = await GetViewAsync(library);
        var items = await GetItemsAsync($"Items?userId={{0}}&parentId={view.Id}{filter}");
        Assert.Equal(expectedNames, string.Join('|', items.Select(i => i.Name).Order(StringComparer.Ordinal)));
    }

    [Fact]
    public async Task Latest_ShowsWhatWasAdded()
    {
        var movies = await _server.GetAsync<BaseItemDto[]>($"Items/Latest?userId={{0}}&parentId={(await GetViewAsync("Movies")).Id}");
        Assert.Equal(["Alien (1979)", "Brazil (1985)"], movies.Select(i => i.Name).Order());

        // Episodes are grouped.
        var shows = await _server.GetAsync<BaseItemDto[]>($"Items/Latest?userId={{0}}&parentId={(await GetViewAsync("Shows")).Id}");
        Assert.Equal([("Farscape", BaseItemKind.Series), ("Firefly", BaseItemKind.Series)], shows.Select(i => (i.Name, i.Type)).OrderBy(i => i.Name));

        var music = await _server.GetAsync<BaseItemDto[]>($"Items/Latest?userId={{0}}&parentId={(await GetViewAsync("Music")).Id}");
        Assert.Equal(("First Album", BaseItemKind.MusicAlbum), Assert.Single(music.Select(i => (i.Name, i.Type))));
    }

    [Fact]
    public async Task Series_HasSeasonsAndEpisodes()
    {
        var series = (await GetItemsAsync("Items?userId={0}&recursive=true&includeItemTypes=Series&searchTerm=Firefly")).Single();
        var seasons = await GetItemsAsync($"Shows/{series.Id}/Seasons?userId={{0}}");
        Assert.Equal([("Season 1", 1), ("Season 2", 2)], seasons.Select(s => (s.Name, s.IndexNumber!.Value)));

        var episodes = await GetItemsAsync($"Shows/{series.Id}/Episodes?userId={{0}}&seasonId={seasons[0].Id}");
        Assert.Equal([1, 2], episodes.Select(e => e.IndexNumber!.Value));
        Assert.All(episodes, e => Assert.Equal((series.Id, "Firefly", seasons[0].Id, "Season 1"), (e.SeriesId, e.SeriesName, e.SeasonId, e.SeasonName)));

        var children = await GetItemsAsync($"Items?userId={{0}}&parentId={seasons[0].Id}");
        Assert.Equal(episodes.Select(e => e.Id), children.Select(e => e.Id));

        var nextUp = await GetItemsAsync($"Shows/NextUp?userId={{0}}&seriesId={series.Id}&enableResumable=false");
        Assert.Equal(episodes[0].Id, Assert.Single(nextUp).Id);
    }

    [Fact]
    public async Task Movie_HasExtrasVersionsAndAncestors()
    {
        var movies = await GetItemsAsync("Items?userId={0}&recursive=true&includeItemTypes=Movie&sortBy=SortName");
        var alien = await _server.GetAsync<BaseItemDto>($"Items/{movies[0].Id}?userId={{0}}");
        Assert.Equal(("Alien (1979)", 1979, 1), (alien.Name, alien.ProductionYear, alien.LocalTrailerCount));
        Assert.Equal("Teaser", Assert.Single(await _server.GetAsync<BaseItemDto[]>($"Items/{alien.Id}/LocalTrailers?userId={{0}}")).Name);

        var brazil = await _server.GetAsync<BaseItemDto>($"Items/{movies[1].Id}?userId={{0}}");
        Assert.Equal(2, brazil.MediaSources!.Length);

        var ancestors = await _server.GetAsync<BaseItemDto[]>($"Items/{alien.Id}/Ancestors?userId={{0}}");
        Assert.Contains(ancestors, a => a.Name == "Movies");
    }

    [Fact]
    public async Task Counts_IncludeEverythingOnce()
    {
        var counts = await _server.GetAsync<ItemCounts>("Items/Counts?userId={0}");
        Assert.Equal((2, 2, 4, 2, 1), (counts.MovieCount, counts.SeriesCount, counts.EpisodeCount, counts.SongCount, counts.AlbumCount));
    }

    [Fact]
    public async Task ChildrenInMemory_FollowTheNextScan()
    {
        var libraryManager = _server.Services.GetRequiredService<ILibraryManager>();
        var series = (await GetItemsAsync("Items?userId={0}&recursive=true&includeItemTypes=Series&searchTerm=Farscape")).Single();
        Assert.Equal(["Farscape S01E01"], GetEpisodes());

        _server.AddFiles("Shows/Farscape/Farscape S01E02.mkv");
        var result = await _server.ScanAsync(new ScanRequest { Mode = ScanMode.Path, RootPaths = [ScannedServer.GetPath("Shows/Farscape")] });
        Assert.Equal(1, result.ItemsAdded);
        Assert.Equal(["Farscape S01E01", "Farscape S01E02"], GetEpisodes());
        Assert.Equal(2, (await GetItemsAsync($"Shows/{series.Id}/Episodes?userId={{0}}")).Count);

        _server.Remove("Shows/Farscape/Farscape S01E02.mkv");
        result = await _server.ScanAsync(new ScanRequest());
        Assert.Equal((0, 1), (result.ItemsAdded, result.ItemsRemoved));
        Assert.Equal(["Farscape S01E01"], GetEpisodes());
        Assert.Single(await GetItemsAsync($"Shows/{series.Id}/Episodes?userId={{0}}"));

        // The same instance that the server keeps, whose list of children has to follow.
        List<string> GetEpisodes() => ((Folder)libraryManager.GetItemById(series.Id)!).Children.Where(c => c is MediaBrowser.Controller.Entities.TV.Episode).Select(c => c.Name).Order().ToList();
    }

    private async Task<IReadOnlyList<BaseItemDto>> GetItemsAsync(string url) => (await _server.GetAsync<QueryResult<BaseItemDto>>(url)).Items;

    private async Task<BaseItemDto> GetViewAsync(string name) => (await GetItemsAsync("UserViews?userId={0}")).Single(v => v.Name == name);
}
