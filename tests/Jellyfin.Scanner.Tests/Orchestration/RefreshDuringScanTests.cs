using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Enrichment;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// Somebody identifies or refreshes an item while its library is scanned, which can take hours. The refresh does not wait for the scan,
/// and the scan does not undo it. An online provider that does not answer stands for a long scan.
/// </summary>
[Collection(ServerHostTests.Name)]
public class RefreshDuringScanTests
{
    private const string Alien = "Alien (1979)/Alien (1979).mkv";
    private const string AlienVersion = "Alien (1979)/Alien (1979) - 4K.mkv";
    private const string Slow = "Slow (2000)/Slow (2000).mkv";
    private const string Episode = "Show/Season 1/Show S01E01.mkv";
    private const string NewEpisode = "Show/Season 1/Show S01E02.mkv";

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);

    private readonly TaskCompletionSource _hasStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _mayGoOn = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Func<ItemLookupInfo, bool> _isSlow = _ => false;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IdentifiedMovie_DoesNotWaitAndStaysIdentified(bool isScanAhead)
    {
        await using var host = await CreateAsync(CollectionType.movies, Alien, AlienVersion);
        var id = host.GetItem<Movie>(Alien).Id;
        host.AddFile(Slow);

        // Either the scan is not done with another movie, or it is just looking up this one.
        _isSlow = isScanAhead ? i => IsNamed(i, "Slow") : i => IsNamed(i, "Alien") && i.GetProviderId(MetadataProvider.Tmdb) is null;
        var scan = await StartScanAsync(host, new ScanRequest { Mode = ScanMode.ScanAll, RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh } });

        await IdentifyAsync(host, id, "348");

        Assert.False(scan.IsCompleted);
        Assert.Equal(["348 Movie 348", "348 Movie 348"], GetMovies());
        _mayGoOn.SetResult();
        Assert.Equal(ScanStatus.Completed, (await scan.WaitAsync(_timeout, TestContext.Current.CancellationToken)).Status);
        Assert.Equal(["348 Movie 348", "348 Movie 348"], GetMovies());
        Assert.Equal(id, host.GetItem<Movie>(Alien).Id);

        IEnumerable<string> GetMovies()
            => new[] { Alien, AlienVersion }.Select(host.GetItem<Movie>).Select(m => $"{m.GetProviderId(MetadataProvider.Tmdb)} {m.Tagline}");
    }

    // The scan has loaded the series before that, and looks up the new episode with it.
    [Fact]
    public async Task IdentifiedSeries_GivesItsNewEpisodesTheRightMetadata()
    {
        await using var host = await CreateAsync(CollectionType.tvshows, Episode);
        var id = host.GetItem<Series>("Show").Id;
        host.AddFile(NewEpisode);
        _isSlow = i => i is EpisodeInfo { IndexNumber: 2 } e && !e.SeriesProviderIds.ContainsKey("Tmdb");
        var scan = await StartScanAsync(host, new ScanRequest());

        await IdentifyAsync(host, id, "1437");

        Assert.False(scan.IsCompleted);
        Assert.Equal(("1437", "Episode of 1437"), (host.GetItem<Series>("Show").GetProviderId(MetadataProvider.Tmdb), host.GetItem<Episode>(Episode).Overview));
        _mayGoOn.SetResult();
        await scan.WaitAsync(_timeout, TestContext.Current.CancellationToken);
        Assert.Equal(
            ("1437", "Episode of 1437", "Episode of 1437"),
            (host.GetItem<Series>("Show").GetProviderId(MetadataProvider.Tmdb), host.GetItem<Episode>(Episode).Overview, host.GetItem<Episode>(NewEpisode).Overview));
        Assert.Equal("1437", host.LibraryManager.GetItemById(id)!.GetProviderId(MetadataProvider.Tmdb));
    }

    // Here the refresh is the slow one.
    [Fact]
    public async Task MovieDeletedByAScan_DoesNotComeBackWithItsRefresh()
    {
        await using var host = await CreateAsync(CollectionType.movies, Alien, Slow);
        var id = host.GetItem<Movie>(Slow).Id;
        _isSlow = i => i.GetProviderId(MetadataProvider.Tmdb) == "1";
        var refresh = IdentifyAsync(host, id, "1");
        await _hasStarted.Task.WaitAsync(_timeout, TestContext.Current.CancellationToken);

        host.Remove(Slow);
        await host.Scanner.QueueScan(new ScanRequest()).WaitAsync(_timeout, TestContext.Current.CancellationToken);
        Assert.False(refresh.IsCompleted);
        _mayGoOn.SetResult();
        await refresh.WaitAsync(_timeout, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(host.GetItems(), i => i.Id.Equals(id));
    }

    // The refresh includes what is new in the folder. So it is only next to other scans, not next to its own search.
    [Fact]
    public async Task QueuedRefreshOfASeries_LooksForNewFilesFirst()
    {
        await using var host = await CreateAsync(CollectionType.tvshows, Episode);
        host.AddFile(NewEpisode);
        _isSlow = i => i is EpisodeInfo { IndexNumber: 2 };
        var modes = new ConcurrentQueue<ScanMode>();
        var isDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Scanner.ScanCompleted += (_, e) =>
        {
            modes.Enqueue(e.Result.Request.Mode);
            if (modes.Count == 2)
            {
                isDone.SetResult();
            }
        };

        host.GetService<IProviderManager>().QueueRefresh(
            host.GetItem<Series>("Show").Id,
            new MetadataRefreshOptions(new DirectoryService(host.FileSystem)) { MetadataRefreshMode = MetadataRefreshMode.FullRefresh },
            RefreshPriority.High);
        await _hasStarted.Task.WaitAsync(_timeout, TestContext.Current.CancellationToken);

        Assert.Equal([ScanMode.ScanPaths], host.Scanner.GetScans().Select(s => s.Request.Mode));
        _mayGoOn.SetResult();
        await isDone.Task.WaitAsync(_timeout, TestContext.Current.CancellationToken);
        Assert.Equal([ScanMode.ScanPaths, ScanMode.EnrichMetadata], modes);
    }

    private static bool IsNamed(ItemLookupInfo info, string name) => info.Name.StartsWith(name, StringComparison.Ordinal);

    private static Task IdentifyAsync(PersistenceHost host, Guid id, string tmdbId)
        => host.GetService<IProviderManager>()
            .RefreshFullItem(
                host.LibraryManager.GetItemById(id)!,
                new MetadataRefreshOptions(new DirectoryService(host.FileSystem))
                {
                    MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                    ImageRefreshMode = MetadataRefreshMode.FullRefresh,
                    ReplaceAllMetadata = true,
                    RemoveOldMetadata = true,
                    SearchResult = new RemoteSearchResult { Name = "Picked", SearchProviderName = "Online", ProviderIds = new() { ["Tmdb"] = tmdbId } }
                },
                CancellationToken.None)
            .WaitAsync(_timeout, TestContext.Current.CancellationToken);

    private async Task<Task<ScanResult>> StartScanAsync(PersistenceHost host, ScanRequest request)
    {
        var scan = host.Scanner.QueueScan(request);
        await _hasStarted.Task.WaitAsync(_timeout, TestContext.Current.CancellationToken);
        return scan;
    }

    private async Task<PersistenceHost> CreateAsync(CollectionType type, params string[] files)
    {
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", type, string.Join('\n', files)), s =>
        {
            Add<Movie, MovieInfo>(s, i => new Movie { Tagline = "Movie " + i.GetProviderId(MetadataProvider.Tmdb) });
            Add<Series, SeriesInfo>(s, i => new Series { Overview = "Series " + i.GetProviderId(MetadataProvider.Tmdb) });
            Add<Episode, EpisodeInfo>(s, i => new Episode { Overview = "Episode of " + i.SeriesProviderIds.GetValueOrDefault("Tmdb") });
        });
        await host.ScanAsync();
        return host;
    }

    private void Add<T, TLookup>(IServiceCollection services, Func<TLookup, T> find)
        where T : BaseItem, IHasLookupInfo<TLookup>
        where TLookup : ItemLookupInfo, new()
        => services.AddSingleton<IMetadataProvider>(new FakeRemoteProvider<T, TLookup>("Online", i =>
        {
            if (_isSlow(i) && !_mayGoOn.Task.IsCompleted)
            {
                _hasStarted.TrySetResult();
                Assert.True(_mayGoOn.Task.Wait(_timeout));
            }

            var item = find(i);
            if (i.GetProviderId(MetadataProvider.Tmdb) is { } id)
            {
                item.SetProviderId(MetadataProvider.Tmdb, id);
            }

            return new MetadataResult<T> { HasMetadata = true, Item = item };
        }));
}
