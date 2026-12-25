using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Playlists;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Enrichment;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Providers;
using MediaBrowser.Providers.Manager;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// Refreshes through the provider manager that are passed to the scanner.
/// </summary>
[Collection(ServerHostTests.Name)]
public class RefreshQueueTests
{
    private const string Film = "Film (2000)/Film (2000).mkv";
    private const string E1 = "Show/Season 1/Show S01E01.mkv";
    private const string NewFilm = "Other (2001)/Other (2001).mkv";
    private const string NewEpisode = "Show/Season 1/Show S01E02.mkv";

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);

    public static TheoryData<BaseItem, bool> Items => new()
    {
        { new Book(), true },
        { new Person(), true },
        { new CollectionFolder(), true },
        { new UserView(), false },
        { new AggregateFolder(), false },
        { new UserRootFolder(), false },
        { new PlaylistsFolder(), false },
        { new LiveTvProgram(), false },
        { new Book { ChannelId = Guid.NewGuid() }, false }
    };

    [Theory]
    [MemberData(nameof(Items))]
    public void Supports_OnlyWhatIsMadeFromFiles(BaseItem item, bool expected) => Assert.Equal(expected, ScannerRefreshQueue.Supports(item));

    [Fact]
    public async Task Movie_IsRefreshedWithTheOptions()
    {
        await using var host = await CreateAsync(CollectionType.movies, Film);

        var request = Assert.Single(await RefreshAsync(host, host.GetItem<Movie>(Film).Id, CreateOptions(host.FileSystem, MetadataRefreshMode.FullRefresh, o => o.RegenerateTrickplay = true), RefreshPriority.High, 1));

        Assert.Equal((ScanMode.EnrichMetadata, RefreshPriority.High), (request.Mode, request.Priority));
        Assert.Equal([host.GetItem<Movie>(Film).Id], request.ItemIds);
        Assert.Equal(new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ImageRefreshMode = MetadataRefreshMode.FullRefresh, RegenerateTrickplay = true }, request.RefreshOptions);
    }

    [Fact]
    public async Task Folder_IsAlsoSearched()
    {
        await using var host = await CreateAsync(CollectionType.tvshows, E1);
        var series = host.GetItem<Series>("Show");

        var requests = await RefreshAsync(host, series.Id, CreateOptions(host.FileSystem, MetadataRefreshMode.FullRefresh, o => o.ReplaceAllMetadata = true), RefreshPriority.Normal, 2);

        Assert.Equal([ScanMode.ScanPaths, ScanMode.EnrichMetadata], requests.Select(r => r.Mode));
        Assert.Equal((ScanRefreshOptions.Default, series.Path), (requests[0].RefreshOptions, requests[0].RootPaths.Single()));
        Assert.Equal((true, series.Id), (requests[1].RefreshOptions.ReplaceAllMetadata, requests[1].ItemIds.Single()));
    }

    [Theory]
    [InlineData(MetadataRefreshMode.Default, false, ScanMode.ScanChanged)]
    [InlineData(MetadataRefreshMode.None, false, ScanMode.ScanChanged)]
    [InlineData(MetadataRefreshMode.Default, true, ScanMode.ScanAll)]
    [InlineData(MetadataRefreshMode.FullRefresh, false, ScanMode.ScanAll)]
    public async Task Library_IsScanned(MetadataRefreshMode refreshMode, bool replaceAllImages, ScanMode expected)
    {
        await using var host = await CreateAsync(CollectionType.movies, Film);

        var request = Assert.Single(await RefreshAsync(host, host.LibraryId, CreateOptions(host.FileSystem, refreshMode, o => o.ReplaceAllImages = replaceAllImages), RefreshPriority.Low, 1));

        Assert.Equal((expected, RefreshPriority.Low, host.LibraryId), (request.Mode, request.Priority, request.LibraryIds.Single()));
        Assert.Equal(new ScanRefreshOptions { MetadataRefreshMode = refreshMode, ImageRefreshMode = refreshMode, ReplaceAllImages = replaceAllImages }, request.RefreshOptions);
    }

    /// <summary>
    /// What the scan finds is refreshed as the caller asked, as the children of the library were before.
    /// </summary>
    /// <param name="metadataMode">How metadata is refreshed.</param>
    /// <param name="imageMode">How images are refreshed.</param>
    /// <param name="expected">Which providers run for a new file.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(MetadataRefreshMode.None, MetadataRefreshMode.ValidationOnly, "")]
    [InlineData(MetadataRefreshMode.Default, MetadataRefreshMode.ValidationOnly, "Local, Online")]
    [InlineData(MetadataRefreshMode.Default, MetadataRefreshMode.Default, "Local, Online, Images")]
    public async Task Library_NewFile_IsRefreshedWithTheOptions(MetadataRefreshMode metadataMode, MetadataRefreshMode imageMode, string expected)
        => Assert.Equal(expected, await GetProvidersOfNewFileAsync(CollectionType.movies, Film, NewFilm, h => h.LibraryId, 1, metadataMode, imageMode));

    /// <summary>
    /// The same for a folder, whose children were refreshed with the options of the folder.
    /// </summary>
    /// <param name="metadataMode">How metadata is refreshed.</param>
    /// <param name="imageMode">How images are refreshed.</param>
    /// <param name="expected">Which providers run for a new file.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(MetadataRefreshMode.None, MetadataRefreshMode.ValidationOnly, "")]
    [InlineData(MetadataRefreshMode.Default, MetadataRefreshMode.ValidationOnly, "Local, Online")]
    [InlineData(MetadataRefreshMode.Default, MetadataRefreshMode.Default, "Local, Online, Images")]
    public async Task Folder_NewFile_IsRefreshedWithTheOptions(MetadataRefreshMode metadataMode, MetadataRefreshMode imageMode, string expected)
        => Assert.Equal(expected, await GetProvidersOfNewFileAsync(CollectionType.tvshows, E1, NewEpisode, h => h.GetItem<Series>("Show").Id, 2, metadataMode, imageMode));

    /// <summary>
    /// A new file that a refresh found without its metadata gets it in the next scan.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Library_NewFileRefreshedWithImagesOnly_GetsMetadataInTheNextScan()
    {
        var (host, providers) = await CreateWithNewFileAsync(CollectionType.movies, Film, NewFilm);
        await using (host)
        {
            var options = CreateOptions(host.FileSystem, MetadataRefreshMode.None, o => o.ImageRefreshMode = MetadataRefreshMode.Default);
            await RefreshAsync(host, host.LibraryId, options, RefreshPriority.Normal, 1);
            Assert.Equal("Images", providers.GetProviders(host.GetPath(NewFilm)));
            providers.Clear();

            await host.ScanAsync();

            Assert.Equal("Local, Online, Images", providers.GetProviders(host.GetPath(NewFilm)));
        }
    }

    [Fact]
    public async Task LibraryOfCollections_AlsoRefreshesTheCollections()
    {
        await using var host = await CreateAsync(CollectionType.boxsets, "Trilogy [boxset]/collection.xml");

        var requests = await RefreshAsync(host, host.LibraryId, CreateOptions(host.FileSystem, MetadataRefreshMode.FullRefresh), RefreshPriority.Normal, 2);

        Assert.Equal([ScanMode.ScanAll, ScanMode.EnrichMetadata], requests.Select(r => r.Mode));
        Assert.Equal(((CollectionFolder)host.LibraryManager.GetItemById(host.LibraryId)!).PhysicalFolderIds, requests[1].ItemIds);
        Assert.Single(requests[1].ItemIds);
    }

    [Fact]
    public async Task WhileItRuns_ItIsShown()
    {
        using var isBusy = new ManualResetEventSlim();
        using var canGoOn = new ManualResetEventSlim();
        var library = new FixtureLibrary("Movies", CollectionType.movies, Film);
        await using var host = await PersistenceHost.CreateAsync(library);
        library.SetMetadata(Film, _ =>
        {
            isBusy.Set();
            canGoOn.Wait(_timeout);
        });
        var providerManager = host.GetService<IProviderManager>();
        var folder = ((CollectionFolder)host.LibraryManager.GetItemById(host.LibraryId)!).GetPhysicalFolders().Single();
        var events = new ConcurrentQueue<string>();
        var completed = new TaskCompletionSource();
        providerManager.RefreshStarted += (_, e) => events.Enqueue($"Started {e.Argument.Id}");
        providerManager.RefreshProgress += (_, e) => events.Enqueue($"Progress {e.Argument.Item1.Id}");
        providerManager.RefreshCompleted += (_, e) =>
        {
            events.Enqueue($"Completed {e.Argument.Id}");
            completed.TrySetResult();
        };

        // The library itself is refreshed first. Only then its folder is.
        providerManager.QueueRefresh(host.LibraryId, CreateOptions(host.FileSystem, MetadataRefreshMode.Default), RefreshPriority.Normal);
        Assert.Contains(host.LibraryId, providerManager.GetRefreshQueue());
        var isStarted = isBusy.Wait(_timeout, TestContext.Current.CancellationToken);
        Assert.Empty(host.Errors);
        Assert.True(isStarted);
        Assert.NotNull(host.LibraryManager.GetItemById(host.LibraryId)!.GetRefreshProgress());

        canGoOn.Set();
        await completed.Task.WaitAsync(_timeout, TestContext.Current.CancellationToken);
        await WaitForAsync(() => providerManager.GetRefreshQueue().Count == 0);
        Assert.Null(host.LibraryManager.GetItemById(host.LibraryId)!.GetRefreshProgress());
        Assert.Equal([$"Started {folder.Id}", $"Progress {folder.Id}", $"Completed {folder.Id}"], events.Distinct());
        Assert.Equal($"Completed {folder.Id}", events.Last());
    }

    [Theory]
    [InlineData(ScanStatus.Completed, null)]
    [InlineData(ScanStatus.Cancelled, typeof(OperationCanceledException))]
    [InlineData(ScanStatus.Failed, typeof(InvalidOperationException))]
    public async Task RefreshFullItem_TellsHowItEnded(ScanStatus status, Type? expected)
    {
        var scanner = new Mock<ILibraryScanner>();
        scanner.Setup(s => s.RunAsync(It.IsAny<ScanRequest>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScanRequest r, IProgress<double>? _, CancellationToken _) => new ScanResult { Request = r, Status = status });
        using var queue = new ScannerRefreshQueue(new Lazy<ILibraryScanner>(scanner.Object), new Lazy<IItemRefresher>(Mock.Of<IItemRefresher>()), Mock.Of<ILibraryManager>(), NullLogger.Instance);

        var exception = await Record.ExceptionAsync(() => queue.RunAsync(new Book { Id = Guid.NewGuid() }, CreateOptions(new InMemoryFileSystem(), MetadataRefreshMode.Default), TestContext.Current.CancellationToken));

        Assert.Equal(expected, exception?.GetType());
    }

    private static MetadataRefreshOptions CreateOptions(IFileSystem fileSystem, MetadataRefreshMode mode, Action<MetadataRefreshOptions>? configure = null)
    {
        var options = new MetadataRefreshOptions(new DirectoryService(fileSystem)) { MetadataRefreshMode = mode, ImageRefreshMode = mode };
        configure?.Invoke(options);
        return options;
    }

    private static async Task<PersistenceHost> CreateAsync(CollectionType type, string files)
    {
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", type, files));
        await host.ScanAsync();
        return host;
    }

    /// <summary>
    /// Adds a file and refreshes something that contains it.
    /// </summary>
    /// <returns>The providers that ran for the file.</returns>
    private static async Task<string> GetProvidersOfNewFileAsync(
        CollectionType type,
        string files,
        string newFile,
        Func<PersistenceHost, Guid> getRefreshedId,
        int expectedScans,
        MetadataRefreshMode metadataMode,
        MetadataRefreshMode imageMode)
    {
        var (host, providers) = await CreateWithNewFileAsync(type, files, newFile);
        await using (host)
        {
            var options = CreateOptions(host.FileSystem, metadataMode, o => o.ImageRefreshMode = imageMode);
            await RefreshAsync(host, getRefreshedId(host), options, RefreshPriority.Normal, expectedScans);

            var path = host.GetPath(newFile);
            Assert.Contains(host.GetItems(), i => i.Path == path);
            return providers.GetProviders(path);
        }
    }

    /// <summary>
    /// Scans a library and then adds a file to it.
    /// </summary>
    /// <returns>The host, and what records the providers that run.</returns>
    private static async Task<(PersistenceHost Host, ProviderRecorder Providers)> CreateWithNewFileAsync(CollectionType type, string files, string newFile)
    {
        var providers = new ProviderRecorder();
        var library = new FixtureLibrary("Library", type, files);
        var host = await PersistenceHost.CreateAsync(library, providers.Register);
        await host.ScanAsync();
        Assert.Empty(host.Errors);
        providers.AddLocal(library, newFile);
        host.AddFile(newFile);
        return (host, providers);
    }

    private static async Task<IReadOnlyList<ScanRequest>> RefreshAsync(PersistenceHost host, Guid id, MetadataRefreshOptions options, RefreshPriority priority, int expectedCount)
    {
        var results = new ConcurrentQueue<ScanResult>();
        host.Scanner.ScanCompleted += (_, e) => results.Enqueue(e.Result);

        var providerManager = host.GetService<IProviderManager>();
        providerManager.QueueRefresh(id, options, priority);
        await WaitForAsync(() => results.Count >= expectedCount && providerManager.GetRefreshQueue().Count == 0);

        Assert.Empty(host.Errors);
        return results.OrderBy(r => r.StartedUtc).Select(r => r.Request).ToList();
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(_timeout);
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    /// <summary>
    /// Records which providers run for a file.
    /// </summary>
    private sealed class ProviderRecorder
    {
        private readonly FakeRemoteProvider<Movie, MovieInfo> _movies = new("Online", _ => null);
        private readonly FakeRemoteProvider<Episode, EpisodeInfo> _episodes = new("Online", _ => null);
        private readonly RecordingImageProvider _images = new();
        private readonly ConcurrentQueue<string> _local = new();

        public void Register(IServiceCollection services)
        {
            services.AddSingleton<IMetadataProvider>(_movies);
            services.AddSingleton<IMetadataProvider>(_episodes);
            services.AddSingleton<IImageProvider>(_images);
        }

        /// <summary>
        /// Gives a file metadata of its own, as an NFO file would.
        /// </summary>
        public void AddLocal(FixtureLibrary library, string relativePath)
        {
            var path = library.GetFullPath(relativePath);
            library.SetMetadata(relativePath, _ => _local.Enqueue(path));
        }

        public string GetProviders(string path)
        {
            var providers = new[]
            {
                (Name: "Local", HasRun: _local.Contains(path)),
                (Name: "Online", HasRun: _movies.Lookups.Any(l => l.Path == path) || _episodes.Lookups.Any(l => l.Path == path)),
                (Name: "Images", HasRun: _images.Paths.Contains(path))
            };
            return string.Join(", ", providers.Where(p => p.HasRun).Select(p => p.Name));
        }

        public void Clear()
        {
            _local.Clear();
            _movies.Lookups.Clear();
            _episodes.Lookups.Clear();
            _images.Paths.Clear();
        }
    }

    /// <summary>
    /// Offers online images of videos, but has none. Nothing is downloaded and saved.
    /// </summary>
    private sealed class RecordingImageProvider : IRemoteImageProvider
    {
        public string Name => "Recording";

        public ConcurrentQueue<string?> Paths { get; } = new();

        public bool Supports(BaseItem item) => item is Video;

        public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => [ImageType.Primary];

        public Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
        {
            Paths.Enqueue(item.Path);
            return Task.FromResult(Enumerable.Empty<RemoteImageInfo>());
        }

        public Task<System.Net.Http.HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
