using System;
using System.Collections.Generic;
using System.IO;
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
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// Somebody edits an item while a scan or a refresh works on it. The edit is saved in between, and must not be lost with what was loaded
/// before. An online provider that saves the edit when it is asked stands for the time that takes.
/// </summary>
[Collection(ServerHostTests.Name)]
public class ConcurrentEditTests
{
    private const string Alien = "Alien (1979)/Alien (1979).mkv";
    private const string Brazil = "Brazil (1985)/Brazil (1985).mkv";
    private const string Episode = "Show/Season 1/Show S01E01.mkv";
    private const string OtherEpisode = "Show/Season 1/Show S01E02.mkv";
    private const string NewEpisode = "Show/Season 1/Show S01E03.mkv";

    private Func<Task>? _edit;
    private int _probes;

    [Fact]
    public async Task MovieAddedToCollection_StaysAfterItsRefresh()
    {
        await using var host = await CreateAsync<BoxSet, BoxSetInfo>(CollectionType.movies, () => new BoxSet { Overview = "Found" }, Alien, Brazil);
        var path = Path.Combine(FixtureLibrary.MemoryRoot, "config", "unused", "collections", "Set [boxset]");
        host.FileSystem.AddDirectory(path);
        var set = new BoxSet { Id = Guid.NewGuid(), Name = "Set", Path = path, LinkedChildren = [LinkedChild.Create(host.GetItem<Movie>(Brazil))] };
        host.LibraryManager.CreateItem(set, null);
        _edit = () => EditAsync<BoxSet>(host, set.Id, s => s.LinkedChildren = [.. s.LinkedChildren, LinkedChild.Create(host.GetItem<Movie>(Alien))]);

        await RefreshAsync(host, set);

        Assert.Null(_edit);
        var stored = host.GetItems().OfType<BoxSet>().Single();
        Assert.Equal(("Found", 2), (stored.Overview, stored.LinkedChildren.Length));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditedMovie_KeepsTheEdit(bool isScan)
    {
        await using var host = await CreateAsync<Movie, MovieInfo>(CollectionType.movies, () => new Movie { Tagline = "Found" }, Alien);
        var id = host.GetItem<Movie>(Alien).Id;
        _edit = () => EditAsync<Movie>(host, id, m => (m.Tags, m.CustomRating) = (["Mine"], "PG"));

        await (isScan
            ? host.ScanAsync(new ScanRequest { Mode = ScanMode.ScanAll, RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh } })
            : RefreshAsync(host, host.GetItem<Movie>(Alien)));

        Assert.Null(_edit);
        var stored = host.GetItem<Movie>(Alien);
        Assert.Equal(("Found", "Mine", "PG"), (stored.Tagline, string.Join(',', stored.Tags), stored.CustomRating));
        Assert.Equal(("Found", "Mine"), GetCached<Movie>(host, id, m => (m.Tagline, string.Join(',', m.Tags))));
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    // The scan knows more about this file than the database: that it is another one, and that it has a second version now.
    [Fact]
    public async Task EditOfAMovieWhoseFileChanged_KeepsWhatTheScanFound()
    {
        const string Version = "Alien (1979)/Alien (1979) - 4K.mkv";
        await using var host = await CreateAsync<Movie, MovieInfo>(CollectionType.movies, () => new Movie { Tagline = "Found" }, Alien);
        var id = host.GetItem<Movie>(Alien).Id;
        _edit = () => EditAsync<Movie>(host, id, m => m.Tags = ["Mine"]);
        host.FileSystem.AddFile(host.GetPath(Alien), 7777, InMemoryFileSystem.Timestamp.AddDays(1));
        host.AddFile(Version, 8888);
        _probes = 0;

        await host.ScanAsync();

        Assert.Null(_edit);
        var stored = host.GetItem<Movie>(Alien);
        Assert.Equal((id, 7777L, "Mine", "Found"), (stored.Id, stored.Size, string.Join(',', stored.Tags), stored.Tagline));
        Assert.Equal([host.GetPath(Version)], stored.LocalAlternateVersions);
        Assert.Equal(id, host.GetItem<Movie>(Version).PrimaryVersionId);
        Assert.NotEqual(0, _probes);
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    // A scan has loaded the series long before it gets to the episodes. Whoever edits it can have loaded it before that.
    [Theory]
    [InlineData(ScanMode.ScanChanged, NewEpisode)]
    [InlineData(ScanMode.ScanAll, NewEpisode)]
    [InlineData(ScanMode.ScanChanged, Episode)]
    [InlineData(ScanMode.ScanChanged, Episode, OtherEpisode)]
    public async Task SeriesEditedWhileItsEpisodesAreScanned_KeepsTheEdit(ScanMode mode, params string[] changed)
    {
        await using var host = await CreateAsync<Episode, EpisodeInfo>(CollectionType.tvshows, () => new Episode { Overview = "Found" }, Episode, OtherEpisode);
        var series = (Series)host.LibraryManager.GetItemById(host.GetItem<Series>("Show").Id)!;
        _edit = async () =>
        {
            (series.Name, series.Tags) = ("Mine", ["Mine"]);
            await series.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None);
        };
        host.ScannerOptions.EnrichmentMaxDegreeOfParallelism = 1;
        foreach (var file in changed)
        {
            host.FileSystem.AddFile(host.GetPath(file), 7777, InMemoryFileSystem.Timestamp.AddDays(1));
        }

        await host.ScanAsync(mode);

        Assert.Null(_edit);
        var stored = host.GetItem<Series>("Show");
        Assert.Equal(("Mine", "Mine"), (stored.Name, string.Join(',', stored.Tags)));
        Assert.Equal(("Mine", "Mine"), GetCached<Series>(host, series.Id, s => (s.Name, string.Join(',', s.Tags))));
        Assert.All(changed.Select(host.GetItem<Episode>), e => Assert.Equal(("Mine", "Found"), (e.SeriesName, e.Overview)));
    }

    // The scan must not wait for the end of that.
    [Fact]
    public async Task MovieEditedAllTheTime_KeepsTheLastEdit()
    {
        await using var host = await CreateAsync<Movie, MovieInfo>(CollectionType.movies, () => new Movie { Tagline = "Found" }, Alien);
        var id = host.GetItem<Movie>(Alien).Id;
        var edits = 0;
        _edit = EditAgainAsync;

        await RefreshAsync(host, host.GetItem<Movie>(Alien));

        Assert.InRange(edits, 2, 5);
        Assert.Equal($"{edits}", Assert.Single(host.GetItem<Movie>(Alien).Tags));

        async Task EditAgainAsync()
        {
            edits++;
            await EditAsync<Movie>(host, id, m => m.Tags = [$"{edits}"]);
            _edit = EditAgainAsync;
        }
    }

    private static async Task EditAsync<T>(PersistenceHost host, Guid id, Action<T> change)
        where T : BaseItem
    {
        var item = (T)host.LibraryManager.GetItemById(id)!;
        change(item);
        await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None);
    }

    // What the rest of the server gets.
    private static TResult GetCached<T, TResult>(PersistenceHost host, Guid id, Func<T, TResult> read)
        where T : BaseItem
        => read((T)host.LibraryManager.GetItemById(id)!);

    private static (string First, string Second) GetCached<T>(PersistenceHost host, Guid id, Func<T, (string First, string Second)> read)
        where T : BaseItem
        => GetCached<T, (string, string)>(host, id, read);

    private static Task RefreshAsync(PersistenceHost host, BaseItem item)
        => host.GetService<IProviderManager>().RefreshFullItem(
            item,
            new MetadataRefreshOptions(new DirectoryService(host.FileSystem)) { MetadataRefreshMode = MetadataRefreshMode.FullRefresh },
            TestContext.Current.CancellationToken);

    private async Task<PersistenceHost> CreateAsync<T, TLookup>(CollectionType type, Func<T> find, params string[] files)
        where T : BaseItem, IHasLookupInfo<TLookup>
        where TLookup : ItemLookupInfo, new()
    {
        var provider = new FakeRemoteProvider<T, TLookup>("Online", _ =>
        {
            var edit = _edit;
            _edit = null;
            edit?.Invoke().GetAwaiter().GetResult();
            return new MetadataResult<T> { HasMetadata = true, Item = find() };
        });
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", type, string.Join('\n', files)), s =>
        {
            s.AddSingleton<IMetadataProvider>(provider);
            AddProbe(s);
        });
        await host.ScanAsync();
        return host;
    }

    private void AddProbe(IServiceCollection services)
    {
        var encoder = new Mock<IMediaEncoder>();
        encoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync((MediaInfoRequest _, CancellationToken _) =>
        {
            Interlocked.Increment(ref _probes);
            return new MediaInfo { Container = "mkv", RunTimeTicks = TimeSpan.TicksPerHour, MediaStreams = [new() { Type = MediaStreamType.Video, Width = 1920, Height = 1080 }] };
        });
        services.AddSingleton(encoder.Object);
        services.AddSingleton<IMetadataProvider, ProbeProvider>();
    }
}
