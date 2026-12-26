using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using Jellyfin.Api.Models.ScannerDtos;
using Jellyfin.Extensions.Json;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Scanner;

/// <summary>
/// Everything in the API that scans or refreshes something.
/// </summary>
public sealed class EntryPointTests : IClassFixture<ScannedServer>
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(15);

    private readonly ScannedServer _server;
    private readonly List<ScanRequest> _scans = [];

    public EntryPointTests(ScannedServer server)
    {
        _server = server;
        Scanner.ScanCompleted += OnScanCompleted;
    }

    private ILibraryScanner Scanner => _server.Services.GetRequiredService<ILibraryScanner>();

    private ILibraryManager LibraryManager => _server.Services.GetRequiredService<ILibraryManager>();

    [Fact]
    public async Task RefreshLibrary_ScansEverything()
    {
        _server.AddFiles("Movies/Casablanca (1942)/Casablanca (1942).mkv");

        await SendAsync("Library/Refresh");

        await WaitForItemAsync("Movie", "Casablanca (1942)");
        AssertScans(ScanMode.ScanChanged);
        Assert.False(LibraryManager.IsScanRunning);
    }

    [Fact]
    public async Task RefreshItem_OfLibrary_FindsNewFiles()
    {
        _server.AddFiles("Music/Band/Second Album/01 - Three.mp3");
        var library = (await GetItemsAsync("UserViews?userId={0}")).Single(v => v.Name == "Music");

        await SendAsync($"Items/{library.Id}/Refresh?metadataRefreshMode=Default&imageRefreshMode=Default");

        await WaitForItemAsync("MusicAlbum", "Second Album");
        AssertScans(ScanMode.ScanChanged);
    }

    [Fact]
    public async Task RefreshItem_OfSeries_FindsNewAndDeletedFiles()
    {
        _server.AddFiles("Shows/Dollhouse/Season 1/Dollhouse S01E01.mkv", "Shows/Dollhouse/Season 1/Dollhouse S01E02.mkv");
        await SendAsync("Library/Refresh");
        var series = await WaitForItemAsync("Series", "Dollhouse");
        await WaitForItemAsync("Episode", "Dollhouse S01E02");

        _scans.Clear();
        _server.AddFiles("Shows/Dollhouse/Season 1/Dollhouse S01E03.mkv");
        _server.Remove("Shows/Dollhouse/Season 1/Dollhouse S01E02.mkv");
        await SendAsync($"Items/{series.Id}/Refresh?metadataRefreshMode=FullRefresh&imageRefreshMode=FullRefresh&replaceAllMetadata=true");

        await WaitForItemAsync("Episode", "Dollhouse S01E03");
        await WaitForAsync(async () => (await FindAsync("Episode", "Dollhouse S01E02")).Count == 0);
        AssertScans(ScanMode.ScanPaths, ScanMode.EnrichMetadata);
    }

    [Fact]
    public async Task ApplySearchCriteria_StoresTheIds()
    {
        var movie = (await FindAsync("Movie", "Brazil (1985)")).Single();
        var searchResult = new RemoteSearchResult { Name = "Brazil", ProductionYear = 1985, ProviderIds = new() { ["Imdb"] = "tt0088846" } };

        using var response = await _server.Client.PostAsJsonAsync($"Items/RemoteSearch/Apply/{movie.Id}?replaceAllImages=false", searchResult, JsonDefaults.Options, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        // Not from memory.
        LibraryManager.UnregisterItem(movie.Id);
        Assert.Equal("tt0088846", LibraryManager.GetItemById(movie.Id)!.ProviderIds["Imdb"]);
        AssertScans(ScanMode.EnrichMetadata);
    }

    [Fact]
    public async Task RemoveMediaPath_RemovesItsItems()
    {
        _server.AddFiles("Old Movies/Metropolis (1927)/Metropolis (1927).mkv", "Old Movies/Nosferatu (1922)/Nosferatu (1922).mkv");
        _server.AddMediaFolder("Movies", "Old Movies");
        await SendAsync("Library/Refresh");
        await WaitForItemAsync("Movie", "Nosferatu (1922)");
        await WaitForItemAsync("Movie", "Metropolis (1927)");

        _scans.Clear();
        var path = Uri.EscapeDataString(ScannedServer.GetPath("Old Movies"));
        using var response = await _server.Client.DeleteAsync($"Library/VirtualFolders/Paths?name=Movies&path={path}&refreshLibrary=true", TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        await WaitForAsync(async () => (await FindAsync("Movie", "Nosferatu (1922)")).Count == 0 && (await FindAsync("Movie", "Metropolis (1927)")).Count == 0);
        Assert.Single(await FindAsync("Movie", "Alien (1979)"));
        AssertScans(ScanMode.ScanChanged);
    }

    [Fact]
    public async Task RenameLibrary_KeepsItsItems()
    {
        var episode = (await FindAsync("Episode", "Firefly S01E01")).Single();
        await SendAsync(string.Format(CultureInfo.InvariantCulture, "UserPlayedItems/{0}?userId={1}", episode.Id, _server.UserId));
        _server.AddFiles("Shows/Firefly/Season 2/Firefly S02E02.mkv");

        await SendAsync("Library/VirtualFolders/Name?name=Shows&newName=Series&refreshLibrary=true");
        try
        {
            // The new episode tells that the scan came this far.
            await WaitForItemAsync("Episode", "Firefly S02E02");
            var library = (await GetItemsAsync("UserViews?userId={0}")).Single(v => v.Name == "Series");
            var items = await GetItemsAsync($"Items?userId={{0}}&recursive=true&includeItemTypes=Episode&enableUserData=true&parentId={library.Id}");
            Assert.True(items.Single(i => i.Id.Equals(episode.Id)).UserData.Played);
            Assert.DoesNotContain(await GetItemsAsync("UserViews?userId={0}"), v => v.Name == "Shows");
            AssertScans(ScanMode.ScanChanged);
        }
        finally
        {
            await SendAsync("Library/VirtualFolders/Name?name=Series&newName=Shows&refreshLibrary=true");

            // Its scan must not end up in another test.
            await WaitForAsync(async () => _scans.Count > 1 && (await GetItemsAsync("UserViews?userId={0}")).Any(v => v.Name == "Shows"));
        }
    }

    [Fact]
    public async Task RefreshProgress_WhileItRunsAndAfter()
    {
        var movies = await FindAsync("Movie", "Alien (1979)");
        var series = (await FindAsync("Series", "Farscape")).Single();
        var library = (await GetItemsAsync("UserViews?userId={0}")).Single(v => v.Name == "Movies");

        // The scan waits for its listeners, so it stays where it is.
        using var isBusy = new ManualResetEventSlim();
        using var canGoOn = new ManualResetEventSlim();
        void OnProgress(object? sender, ScanProgressEventArgs e)
        {
            isBusy.Set();
            canGoOn.Wait(_timeout);
        }

        Scanner.ProgressChanged += OnProgress;
        try
        {
            await SendAsync($"Items/{movies.Single().Id}/Refresh?metadataRefreshMode=Default&imageRefreshMode=Default");
            Assert.True(isBusy.Wait(_timeout, TestContext.Current.CancellationToken));

            var scan = Assert.Single((await _server.GetAsync<ItemRefreshProgressDto>($"Items/{movies.Single().Id}/Refresh")).Scans);
            Assert.Equal((ScanState.Running, ScanMode.EnrichMetadata), (scan.State, scan.Mode));
            Assert.Equal([movies.Single().Id], scan.ItemIds);
            Assert.Equal([library.Id], scan.LibraryIds);
            Assert.NotNull(scan.StartTime);
            Assert.NotNull(scan.Stage);

            var all = await _server.GetAsync<LibraryRefreshProgressDto>("Library/Refresh");
            Assert.Equal((ScanState.Running, scan.Id), (all.State, Assert.Single(all.Scans).Id));
            Assert.Equal(ScanState.Idle, (await _server.GetAsync<ItemRefreshProgressDto>($"Items/{series.Id}/Refresh")).State);
        }
        finally
        {
            canGoOn.Set();
            Scanner.ProgressChanged -= OnProgress;
        }

        await WaitForAsync(() => Task.FromResult(true));
        var after = await _server.GetAsync<ItemRefreshProgressDto>($"Items/{movies.Single().Id}/Refresh");
        Assert.Equal(ScanState.Idle, after.State);
        Assert.Empty(after.Scans);
        using var unknown = await _server.Client.GetAsync($"Items/{Guid.NewGuid()}/Refresh", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task VirtualFolders_HaveDetailsWhileRefreshed()
    {
        using var isBusy = new ManualResetEventSlim();
        using var canGoOn = new ManualResetEventSlim();
        void OnProgress(object? sender, ScanProgressEventArgs e)
        {
            isBusy.Set();
            canGoOn.Wait(_timeout);
        }

        var library = (await GetItemsAsync("UserViews?userId={0}")).Single(v => v.Name == "Movies");
        Scanner.ProgressChanged += OnProgress;
        try
        {
            await SendAsync($"Items/{library.Id}/Refresh?metadataRefreshMode=Default&imageRefreshMode=Default");
            Assert.True(isBusy.Wait(_timeout, TestContext.Current.CancellationToken));

            var folders = await _server.GetAsync<VirtualFolderInfo[]>("Library/VirtualFolders");
            var movies = folders.Single(f => f.Name == "Movies");
            var scan = Assert.Single(Scanner.GetScans());
            Assert.Equal(("Active", scan.Request.CorrelationId), (movies.RefreshStatus, movies.RefreshDetails.ScanId));
            Assert.Equal(scan.Progress?.Stage.ToString(), movies.RefreshDetails.Stage.ToString());
            Assert.All(folders.Where(f => f != movies), f => Assert.Equal(("Idle", null), (f.RefreshStatus, f.RefreshDetails)));
        }
        finally
        {
            canGoOn.Set();
            Scanner.ProgressChanged -= OnProgress;
        }

        await WaitForAsync(() => Task.FromResult(true));
        Assert.All(await _server.GetAsync<VirtualFolderInfo[]>("Library/VirtualFolders"), f => Assert.Null(f.RefreshDetails));
    }

    private void OnScanCompleted(object? sender, ScanCompletedEventArgs e)
    {
        Assert.Null(e.Result.Error);
        _scans.Add(e.Result.Request);
    }

    private void AssertScans(params ScanMode[] modes) => Assert.Equal(modes, _scans.Select(s => s.Mode));

    private async Task SendAsync(string url)
    {
        using var response = await _server.Client.PostAsync(url, null);
        response.EnsureSuccessStatusCode();
    }

    private async Task<IReadOnlyList<BaseItemDto>> GetItemsAsync(string url) => (await _server.GetAsync<QueryResult<BaseItemDto>>(url)).Items;

    private async Task<IReadOnlyList<BaseItemDto>> FindAsync(string type, string name)
        => (await GetItemsAsync($"Items?userId={{0}}&recursive=true&includeItemTypes={type}")).Where(i => i.Name == name).ToList();

    private async Task<BaseItemDto> WaitForItemAsync(string type, string name)
    {
        await WaitForAsync(async () => (await FindAsync(type, name)).Count > 0);
        return (await FindAsync(type, name)).Single();
    }

    // A scan stores items before it is done.
    private async Task WaitForAsync(Func<Task<bool>> condition)
    {
        var task = _server.Services.GetRequiredService<ITaskManager>().ScheduledTasks.Single(t => t.ScheduledTask is RefreshMediaLibraryTask);
        var providerManager = _server.Services.GetRequiredService<IProviderManager>();
        using var timeout = new CancellationTokenSource(_timeout);
        while (!await condition() || task.State != TaskState.Idle || LibraryManager.IsScanRunning || Scanner.IsScanRunning || providerManager.GetRefreshQueue().Count > 0)
        {
            await Task.Delay(50, timeout.Token);
        }
    }
}
