using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Enrichment;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Providers;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// What a refresh of single items has to get right, and a scan of files does not come across.
/// </summary>
[Collection(ServerHostTests.Name)]
public class ItemRefreshTests
{
    private const string Alien = "Alien (1979)/Alien (1979).mkv";
    private const string Song = "Abba/Gold/01.mp3";
    private const string FirstEpisode = "Show/Season 1/Show S01E01.mkv";
    private const string LastEpisode = "Show/Season 1/Show S01E02.mkv";

    private int _probes;

    // The refresh stores the date of the new file. A scan would not see a change after that, so the refresh has to probe it.
    [Fact]
    public async Task ReplacedFile_IsProbedByTheRefresh()
    {
        await using var host = await CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Alien), AddProbe);
        host.FileSystem.AddFile(host.GetPath(Alien), 7777, InMemoryFileSystem.Timestamp.AddDays(1));

        await RefreshAsync(host, host.GetItem<Movie>(Alien), CreateOptions(host, MetadataRefreshMode.Default));

        Assert.Equal((2, 2 * TimeSpan.TicksPerHour), (_probes, host.GetItem<Movie>(Alien).RunTimeTicks));
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
        await RefreshAsync(host, host.GetItem<Movie>(Alien), CreateOptions(host, MetadataRefreshMode.Default));
        Assert.Equal(2, _probes);
    }

    // As PlaylistManager does it.
    [Fact]
    public async Task ChangedPlaylist_SumsUpItsSongs()
    {
        await using var host = await CreateAsync(new FixtureLibrary("Music", CollectionType.music, Song));
        var song = host.GetItem<Audio>(Song);
        (song.RunTimeTicks, song.Genres) = (1000, ["Pop"]);
        host.Save(song);
        var path = Path.Combine(FixtureLibrary.MemoryRoot, "config", "unused", "playlists", "List");
        host.FileSystem.AddDirectory(path);
        var id = Guid.NewGuid();
        host.LibraryManager.CreateItem(new Playlist { Id = id, Name = "List", Path = path, PlaylistMediaType = MediaType.Audio, OwnerUserId = Guid.NewGuid() }, null);
        await host.GetService<IProviderManager>().RefreshSingleItem(host.LibraryManager.GetItemById(id)!, CreateOptions(host, MetadataRefreshMode.Default, true), TestContext.Current.CancellationToken);

        await SetSongsAsync(LinkedChild.Create(song));
        Assert.Equal((1, 1000, "Pop"), GetPlaylist());

        await SetSongsAsync();
        Assert.Equal((0, 0, string.Empty), GetPlaylist());

        async Task SetSongsAsync(params LinkedChild[] songs)
        {
            var playlist = (Playlist)host.LibraryManager.GetItemById(id)!;
            playlist.LinkedChildren = songs;
            await playlist.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, TestContext.Current.CancellationToken);
            await RefreshAsync(host, playlist, CreateOptions(host, MetadataRefreshMode.Default, true));
        }

        (int Songs, long? RunTimeTicks, string Genres) GetPlaylist()
        {
            var playlist = host.GetItems().OfType<Playlist>().Single();
            return (playlist.LinkedChildren.Length, playlist.RunTimeTicks, string.Join(',', playlist.Genres));
        }
    }

    // The provider for missing episodes creates the season and refreshes it. A season that is not virtual and has no files is deleted by
    // the next scan.
    [Theory]
    [InlineData(MetadataRefreshMode.Default)]
    [InlineData(MetadataRefreshMode.FullRefresh)]
    public async Task SeasonOfMissingEpisodes_StaysVirtual(MetadataRefreshMode mode)
    {
        await using var host = await CreateAsync(new FixtureLibrary("Shows", CollectionType.tvshows, FirstEpisode));
        var series = (Series)host.LibraryManager.GetItemById(host.GetItem<Series>("Show").Id)!;
        var season = new Season { Id = Guid.NewGuid(), Name = "Season 2", IndexNumber = 2, IsVirtualItem = true, SeriesId = series.Id, SeriesName = series.Name, SeriesPresentationUniqueKey = series.GetPresentationUniqueKey() };
        series.AddChild(season);

        await host.GetService<IProviderManager>().RefreshSingleItem(season, CreateOptions(host, mode), TestContext.Current.CancellationToken);
        season.AddChild(new Episode { Id = Guid.NewGuid(), Name = "Missing", IndexNumber = 1, ParentIndexNumber = 2, IsVirtualItem = true, SeasonId = season.Id, SeriesId = series.Id, SeriesName = series.Name });
        await host.ScanAsync(ScanMode.ScanAll);

        Assert.True(host.GetItems().OfType<Season>().Single(s => s.IndexNumber == 2).IsVirtualItem);
        Assert.Single(host.GetItems().OfType<Episode>(), e => e.IsVirtualItem);

        host.AddFile("Show/Season 2/Show S02E02.mkv", 2222);
        await host.ScanAsync();

        Assert.False(host.GetItems().OfType<Season>().Single(s => s.IndexNumber == 2).IsVirtualItem);
    }

    // Without a folder, only its episodes tell.
    [Fact]
    public async Task SeasonWithFiles_StaysReal()
    {
        await using var host = await CreateAsync(new FixtureLibrary("Shows", CollectionType.tvshows, "Show/Show S01E01.mkv"));

        await RefreshAsync(host, host.GetItems().OfType<Season>().Single(), CreateOptions(host, MetadataRefreshMode.FullRefresh));

        Assert.False(host.GetItems().OfType<Season>().Single().IsVirtualItem);
    }

    [Theory]
    [InlineData("First")]
    [InlineData("Second")]
    public async Task IdentifiedMovie_GetsTheImagesOfThePickedProvider(string picked)
    {
        await using var host = await CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Alien), s => s
            .AddSingleton<IProviderManager, ProviderManagerWithoutDisk>()
            .AddSingleton<IImageProvider>(new Posters("First"))
            .AddSingleton<IImageProvider>(new Posters("Second")));
        var manager = (ProviderManagerWithoutDisk)host.GetService<IProviderManager>();
        manager.SavedImages.Clear();
        var options = CreateOptions(host, MetadataRefreshMode.FullRefresh);
        (options.ImageRefreshMode, options.ReplaceAllMetadata, options.ReplaceAllImages, options.RemoveOldMetadata) = (MetadataRefreshMode.FullRefresh, true, true, true);
        options.SearchResult = new RemoteSearchResult { Name = "Alien", SearchProviderName = picked, ProviderIds = new() { ["Tmdb"] = "348" } };

        await RefreshAsync(host, host.GetItem<Movie>(Alien), options);

        Assert.Equal($"remote https://{picked}.example/poster.jpg", Assert.Single(manager.SavedImages).Source);
    }

    // Series are sorted by it. The file can also have been deleted in the web client, which a full scan finds out.
    [Theory]
    [InlineData(ScanMode.ScanChanged, false)]
    [InlineData(ScanMode.ScanAll, false)]
    [InlineData(ScanMode.ScanAll, true)]
    public async Task DeletedEpisode_IsNoLongerTheNewestOfTheSeries(ScanMode mode, bool isDeletedByUser)
    {
        await using var host = await CreateAsync(new FixtureLibrary("Shows", CollectionType.tvshows, FirstEpisode));
        host.FileSystem.AddFile(host.GetPath(LastEpisode), 5, InMemoryFileSystem.Timestamp.AddDays(5));
        await host.ScanAsync();
        var (first, last, series) = (host.GetItem<Episode>(FirstEpisode), host.GetItem<Episode>(LastEpisode), host.GetItem<Series>("Show"));
        last.DateCreated = first.DateCreated.AddDays(5);
        series.DateLastMediaAdded = last.DateCreated;
        host.Save(last, series);

        host.Remove(LastEpisode);
        if (isDeletedByUser)
        {
            host.LibraryManager.DeleteItem(host.LibraryManager.GetItemById(last.Id)!, new DeleteOptions { DeleteFileLocation = false });
        }

        await host.ScanAsync(mode);

        Assert.Equal(first.DateCreated, host.GetItem<Series>("Show").DateLastMediaAdded);
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    [Fact]
    public async Task DeletedOlderEpisode_LeavesTheNewestOfTheSeries()
    {
        await using var host = await CreateAsync(new FixtureLibrary("Shows", CollectionType.tvshows, FirstEpisode));
        host.FileSystem.AddFile(host.GetPath(LastEpisode), 5, InMemoryFileSystem.Timestamp.AddDays(5));
        await host.ScanAsync();
        var newest = host.GetItem<Series>("Show").DateLastMediaAdded;

        host.Remove(FirstEpisode);
        await host.ScanAsync();

        Assert.Equal((newest, host.GetItem<Episode>(LastEpisode).DateCreated), (host.GetItem<Series>("Show").DateLastMediaAdded, newest!.Value));
    }

    private static MetadataRefreshOptions CreateOptions(PersistenceHost host, MetadataRefreshMode mode, bool forceSave = false)
        => new(new DirectoryService(host.FileSystem)) { MetadataRefreshMode = mode, ForceSave = forceSave };

    private static Task RefreshAsync(PersistenceHost host, BaseItem item, MetadataRefreshOptions options)
        => host.GetService<IProviderManager>().RefreshFullItem(item, options, TestContext.Current.CancellationToken);

    private static async Task<PersistenceHost> CreateAsync(FixtureLibrary library, Action<IServiceCollection>? configure = null)
    {
        var host = await PersistenceHost.CreateAsync(library, configure);
        await host.ScanAsync();
        return host;
    }

    // Each probe finds another runtime.
    private void AddProbe(IServiceCollection services)
    {
        var encoder = new Mock<IMediaEncoder>();
        encoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MediaInfo { Container = "mkv", RunTimeTicks = ++_probes * TimeSpan.TicksPerHour, MediaStreams = [new() { Type = MediaStreamType.Video, Width = 1920, Height = 1080 }] });
        services.AddSingleton(encoder.Object);
        services.AddSingleton<IMetadataProvider, ProbeProvider>();
    }

    private sealed class Posters(string name) : IRemoteImageProvider
    {
        public string Name => name;

        public bool Supports(BaseItem item) => item is Movie;

        public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => [ImageType.Primary];

        public Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
            => Task.FromResult<IEnumerable<RemoteImageInfo>>([new RemoteImageInfo { ProviderName = name, Type = ImageType.Primary, Url = $"https://{name}.example/poster.jpg", Width = 2000, Height = 3000 }]);

        public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("remote " + url)) { Headers = { { "Content-Type", "image/jpeg" } } } });
    }
}
