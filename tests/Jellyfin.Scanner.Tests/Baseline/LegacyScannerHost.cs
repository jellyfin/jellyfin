using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BitFaster.Caching.Lru;
using Emby.Naming.Common;
using Emby.Naming.Video;
using Emby.Server.Implementations.Data;
using Emby.Server.Implementations.Library;
using Emby.Server.Implementations.Library.Resolvers;
using Emby.Server.Implementations.Localization;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Locking;
using Jellyfin.Database.Providers.Sqlite;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.BaseItemManager;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LibraryTaskScheduler;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Controller.TV;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Tasks;
using MediaBrowser.Providers.Manager;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Jellyfin.Scanner.Tests.Baseline;

/// <summary>
/// The legacy scanner without a server or a disk: the real library manager, resolvers, metadata services and
/// repositories, on an <see cref="InMemoryFileSystem"/> and an in-memory database.
/// </summary>
/// <remarks>
/// Entities reach their services through static properties, so only one host can be in use at a time.
/// </remarks>
internal sealed class LegacyScannerHost : IAsyncDisposable
{
    private readonly FixtureLibrary _library;
    private readonly InMemoryFileSystem _fileSystem = new();
    private readonly ErrorCollectingLoggerProvider _loggerProvider = new();

    // Every context has its own connection to the same database, because the new scanner reads and writes at the same time.
    // The database is gone when the last connection closes, and this one stays open.
    private readonly SqliteConnection _connection = new($"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False");
    private readonly string _rootFolderPath = Path.Combine(FixtureLibrary.MemoryRoot, "config", "root");
    private readonly string _userViewsPath = Path.Combine(FixtureLibrary.MemoryRoot, "config", "root", "default");
    private readonly ServiceProvider _services;
    private readonly LibraryManager _libraryManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="LegacyScannerHost"/> class.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="configure">Adds or replaces services.</param>
    public LegacyScannerHost(FixtureLibrary library, Action<IServiceCollection>? configure = null)
    {
        _library = library;
        AddLibraryToFileSystem();

        _connection.Open();
        _services = CreateServices(configure);
        using (var context = _services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>().CreateDbContext())
        {
            context.Database.EnsureCreated();
        }

        _libraryManager = _services.GetRequiredService<LibraryManager>();
        KeepIgnoreRuleOffTheDisk();
        SetStaticProperties();
        AddParts();
        AddRootFolders();
    }

    public ILibraryManager LibraryManager => _libraryManager;

    public ScannerOptions ScannerOptions { get; } = new();

    public ILocalizationManager Localization => _services.GetRequiredService<ILocalizationManager>();

    /// <summary>
    /// Gets the ID of the library.
    /// </summary>
    public Guid LibraryId => _libraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().Single().Id;

    public IReadOnlyCollection<string> Errors => _loggerProvider.Errors;

    public InMemoryFileSystem FileSystem => _fileSystem;

    /// <summary>
    /// Gets what was read from the database.
    /// </summary>
    public QueryCounter Queries { get; } = new();

    public T GetService<T>()
        where T : notnull
        => _services.GetRequiredService<T>();

    /// <summary>
    /// Does what <see cref="Emby.Server.Implementations.Library.LibraryManager.ValidateMediaLibraryInternal"/> does,
    /// except for its check that every library folder exists on disk and the post-scan tasks, which create folders.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task ScanAsync(CancellationToken cancellationToken)
    {
        await AddLibraryFoldersAsync(cancellationToken);
        await _libraryManager.RootFolder.ValidateChildren(new Progress<double>(), CreateRefreshOptions(), recursive: true, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Stores the library itself, without anything in it.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task AddLibraryFoldersAsync(CancellationToken cancellationToken)
    {
        var root = _libraryManager.RootFolder;
        var userRoot = _libraryManager.GetUserRootFolder();

        foreach (var folder in new Folder[] { root, userRoot })
        {
            folder.Children = null;
            await folder.RefreshMetadata(cancellationToken);
            await folder.ValidateChildren(new Progress<double>(), CreateRefreshOptions(), recursive: false, cancellationToken: cancellationToken);
        }

        foreach (var child in userRoot.Children.OfType<Folder>())
        {
            await child.RefreshMetadata(cancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
        _loggerProvider.Dispose();
    }

    private static void SetPrivateField(object target, string name, object value)
        => GetPrivateField(target, name).SetValue(target, value);

    private static FieldInfo GetPrivateField(object target, string name)
        => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(target.GetType().FullName, name);

    private static IEnumerable<Type> GetImplementations<T>(Assembly assembly)
        => assembly.GetExportedTypes().Where(t => t is { IsClass: true, IsAbstract: false, IsGenericType: false } && t.IsAssignableTo(typeof(T)));

    private MetadataRefreshOptions CreateRefreshOptions() => new(new DirectoryService(_fileSystem));

    private void AddLibraryToFileSystem()
    {
        foreach (var file in _library.Files)
        {
            _fileSystem.AddFile(_library.GetFullPath(file));
        }

        // This is how the server stores a library: a folder with a link to each path and a marker for the type.
        var virtualFolder = Path.Combine(_userViewsPath, _library.Name);
        _fileSystem.AddShortcut(Path.Combine(virtualFolder, _library.Name + ".mblink"), _library.RootPath);
        if (_library.CollectionType is { } collectionType)
        {
            _fileSystem.AddFile(Path.Combine(virtualFolder, collectionType + ".collection"));
        }
    }

    private ServiceProvider CreateServices(Action<IServiceCollection>? configure)
    {
        var appPaths = new Mock<IServerApplicationPaths>();
        appPaths.SetReturnsDefault(Path.Combine(FixtureLibrary.MemoryRoot, "config", "unused"));
        appPaths.Setup(p => p.RootFolderPath).Returns(_rootFolderPath);
        appPaths.Setup(p => p.DefaultUserViewsPath).Returns(_userViewsPath);

        // One worker, so that the items are always found in the same order.
        var configuration = new ServerConfiguration { LibraryScanFanoutConcurrency = 1, LibraryMetadataRefreshConcurrency = 1 };
        var configurationManager = new Mock<IServerConfigurationManager>();
        configurationManager.Setup(c => c.Configuration).Returns(configuration);
        configurationManager.Setup(c => c.CommonConfiguration).Returns(configuration);
        configurationManager.Setup(c => c.GetConfiguration("metadata")).Returns(new MetadataConfiguration());
        configurationManager.Setup(c => c.GetConfiguration("scanner")).Returns(ScannerOptions);
        configurationManager.Setup(c => c.ApplicationPaths).Returns(appPaths.Object);
        configurationManager.As<IConfigurationManager>().Setup(c => c.CommonApplicationPaths).Returns(appPaths.Object);

        var appHost = new Mock<IServerApplicationHost>();
        appHost.Setup(h => h.ExpandVirtualPath(It.IsAny<string>())).Returns((string path) => path);
        appHost.Setup(h => h.ReverseVirtualPath(It.IsAny<string>())).Returns((string path) => path);
#pragma warning disable CS0618 // Those of plugins still run
        appHost.Setup(h => h.GetExports<ILibraryPostScanTask>(It.IsAny<bool>())).Returns(() => _services.GetServices<ILibraryPostScanTask>().ToList());
#pragma warning restore CS0618

        var imageProcessor = new Mock<IImageProcessor>();
        imageProcessor.Setup(p => p.SupportedInputFormats).Returns(["jpg", "jpeg", "png"]);

        var xmlSerializer = new Mock<IXmlSerializer>();
        xmlSerializer.Setup(s => s.DeserializeFromFile(typeof(LibraryOptions), It.IsAny<string>()))
            .Returns(() => new LibraryOptions
            {
                PathInfos = [new MediaPathInfo(_library.RootPath)],
                EnableRealtimeMonitor = false,
                SaveLocalMetadata = false,
                MetadataSavers = _services.GetServices<IMetadataSaver>().Select(s => s.Name).ToArray(),
                AutomaticallyAddToCollection = false
            });

        var dbContextFactory = new Mock<IDbContextFactory<JellyfinDbContext>>();
        var dbOptions = new DbContextOptionsBuilder<JellyfinDbContext>().UseSqlite(_connection.ConnectionString).AddInterceptors(Queries).Options;
        var databaseProvider = new SqliteDatabaseProvider(appPaths.Object, NullLogger<SqliteDatabaseProvider>.Instance);
        JellyfinDbContext CreateDbContext() => new(
            dbOptions,
            NullLogger<JellyfinDbContext>.Instance,
            databaseProvider,
            new NoLockBehavior(NullLogger<NoLockBehavior>.Instance));
        dbContextFactory.Setup(f => f.CreateDbContext()).Returns(CreateDbContext);
        dbContextFactory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(CreateDbContext);

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(_loggerProvider));
        services.AddSingleton<IFileSystem>(_fileSystem);
        services.AddSingleton(appPaths.Object);
        services.AddSingleton<IApplicationPaths>(appPaths.Object);
        services.AddSingleton(configurationManager.Object);
        services.AddSingleton(appHost.Object);
        services.AddSingleton(imageProcessor.Object);
        services.AddSingleton(xmlSerializer.Object);
        services.AddSingleton(dbContextFactory.Object);

        // Real services.
        services.AddSingleton<NamingOptions>();
        services.AddSingleton<VideoListResolver>();
        services.AddSingleton<IDirectoryService, DirectoryService>();
        services.AddSingleton<ILocalizationManager, LocalizationManager>();
        services.AddSingleton<IItemTypeLookup, ItemTypeLookup>();
        services.AddSingleton<BaseItemRepository>();
        services.AddSingleton<IItemRepository>(p => p.GetRequiredService<BaseItemRepository>());
        services.AddSingleton<IItemQueryHelpers>(p => p.GetRequiredService<BaseItemRepository>());
        services.AddSingleton<IItemPersistenceService, ItemPersistenceService>();
        services.AddSingleton<INextUpService, NextUpService>();
        services.AddSingleton<IItemCountService, ItemCountService>();
        services.AddSingleton<ILinkedChildrenService, LinkedChildrenService>();
        services.AddSingleton<IPeopleRepository, PeopleRepository>();
        services.AddSingleton<IMediaStreamRepository, MediaStreamRepository>();
        services.AddSingleton<ILimitedConcurrencyLibraryScheduler, LimitedConcurrencyLibraryScheduler>();
        services.AddSingleton<IBaseItemManager, BaseItemManager>();
        services.AddSingleton<IMemoryCache>(_ => new MemoryCache(new MemoryCacheOptions()));
        services.AddSingleton<DotIgnoreIgnoreRule>();
        services.AddSingleton<LibraryManager>();
        services.AddSingleton<ILibraryManager>(p => p.GetRequiredService<LibraryManager>());
        services.AddSingleton<IProviderManager, ProviderManager>();
        services.AddSingleton(p => new Lazy<IProviderManager>(p.GetRequiredService<IProviderManager>));

        // Not part of what a scan without probing, images and users does.
        services.AddSingleton(Mock.Of<ITaskManager>(t => t.ScheduledTasks == Array.Empty<IScheduledTaskWorker>()));
        AddMock<IUserManager>(services);
        AddMock<IUserDataManager>(services);
        AddMock<IUserViewManager>(services);
        AddMock<ILibraryMonitor>(services);
        AddMock<IPathManager>(services);
        AddMock<IExternalDataManager>(services);
        AddMock<IHttpClientFactory>(services);
        AddMock<ISubtitleManager>(services);
        AddMock<ILyricManager>(services);
        AddMock<IMediaSegmentManager>(services);
        AddMock<ISimilarItemsManager>(services);
        AddMock<IHostApplicationLifetime>(services);
        AddMock<IChapterManager>(services);
        AddMock<IChannelManager>(services);
        AddMock<IMediaSourceManager>(services);
        AddMock<ICollectionManager>(services);
        AddMock<IMediaEncoder>(services);
        AddMock<ITVSeriesManager>(services);
        AddMock<IRecordingsManager>(services);

        configure?.Invoke(services);

        // The legacy scanner only needs one that does nothing.
        services.TryAddSingleton(Mock.Of<ILibraryScanner>());
        services.TryAddSingleton(p => new Lazy<ILibraryScanner>(p.GetRequiredService<ILibraryScanner>));
        return services.BuildServiceProvider();
    }

    private static void AddMock<T>(IServiceCollection services)
        where T : class
    {
        services.AddSingleton(Mock.Of<T>());
        services.AddSingleton(p => new Lazy<T>(p.GetRequiredService<T>));
    }

    /// <summary>
    /// The library manager also asks the <c>.ignore</c> rule directly, and that rule probes the disk for every folder
    /// it has not cached. So cache every folder as having no <c>.ignore</c> file.
    /// </summary>
    private void KeepIgnoreRuleOffTheDisk()
    {
        var rule = _services.GetRequiredService<DotIgnoreIgnoreRule>();
        var cache = GetPrivateField(rule, "_directoryCache").GetValue(rule)!;
        var addOrUpdate = cache.GetType().GetMethod(nameof(FastConcurrentLru<string, string>.AddOrUpdate))!;
        var noIgnoreFile = Activator.CreateInstance(addOrUpdate.GetParameters()[1].ParameterType, [null]);
        foreach (var directory in _fileSystem.DirectoryPaths)
        {
            addOrUpdate.Invoke(cache, [directory, noIgnoreFile]);
        }
    }

    private void SetStaticProperties()
    {
        BaseItem.ChapterManager = _services.GetRequiredService<IChapterManager>();
        BaseItem.ChannelManager = _services.GetRequiredService<IChannelManager>();
        BaseItem.ConfigurationManager = _services.GetRequiredService<IServerConfigurationManager>();
        BaseItem.FileSystem = _fileSystem;
        BaseItem.ItemRepository = _services.GetRequiredService<IItemRepository>();
        BaseItem.ItemCountService = _services.GetRequiredService<IItemCountService>();
        BaseItem.LibraryManager = _libraryManager;
        BaseItem.LocalizationManager = _services.GetRequiredService<ILocalizationManager>();
        BaseItem.Logger = _services.GetRequiredService<ILogger<BaseItem>>();
        BaseItem.MediaSegmentManager = _services.GetRequiredService<IMediaSegmentManager>();
        BaseItem.MediaSourceManager = _services.GetRequiredService<IMediaSourceManager>();
        BaseItem.ProviderManager = _services.GetRequiredService<IProviderManager>();
        BaseItem.UserDataManager = _services.GetRequiredService<IUserDataManager>();
        CollectionFolder.XmlSerializer = _services.GetRequiredService<IXmlSerializer>();
        CollectionFolder.ApplicationHost = _services.GetRequiredService<IServerApplicationHost>();
        Folder.UserViewManager = _services.GetRequiredService<IUserViewManager>();
        Folder.CollectionManager = _services.GetRequiredService<ICollectionManager>();
        Folder.LimitedConcurrencyLibraryScheduler = _services.GetRequiredService<ILimitedConcurrencyLibraryScheduler>();
        Episode.MediaEncoder = _services.GetRequiredService<IMediaEncoder>();
        UserView.TVSeriesManager = _services.GetRequiredService<ITVSeriesManager>();
        Video.RecordingsManager = _services.GetRequiredService<IRecordingsManager>();

        // Library options are cached statically by path, and another host may have used the same paths.
        CollectionFolder.OnCollectionFolderChange();
    }

    private void AddParts()
    {
        // Playlists bypass the file system abstraction: the resolver and the entity both probe the disk directly.
        var resolvers = GetImplementations<IItemResolver>(typeof(LibraryManager).Assembly)
            .Where(t => t != typeof(PlaylistResolver))
            .Select(t => (IItemResolver)ActivatorUtilities.CreateInstance(_services, t));
        _libraryManager.AddParts([ActivatorUtilities.CreateInstance<CoreResolutionIgnoreRule>(_services)], resolvers, [], [], []);

        var metadataServices = GetImplementations<IMetadataService>(typeof(ProviderManager).Assembly)
            .Select(t => (IMetadataService)ActivatorUtilities.CreateInstance(_services, t));
        IMetadataProvider[] metadataProviders =
        [
            new InMemoryMetadataProvider<Movie>(_library),
            new InMemoryMetadataProvider<Series>(_library),
            new InMemoryMetadataProvider<Episode>(_library),
            new InMemoryMetadataProvider<MusicArtist>(_library),
            new InMemoryMetadataProvider<MusicAlbum>(_library),
            new InMemoryMetadataProvider<Audio>(_library)
        ];
        _services.GetRequiredService<IProviderManager>().AddParts(_services.GetServices<IImageProvider>(), metadataServices, metadataProviders, _services.GetServices<IMetadataSaver>(), [], []);
    }

    /// <summary>
    /// Resolves the two root folders the way the library manager does on first use, minus creating them on disk.
    /// </summary>
    private void AddRootFolders()
    {
        var root = ResolveFolder(_rootFolderPath).DeepCopy<Folder, AggregateFolder>();
        SetPrivateField(_libraryManager, "_rootFolder", root);

        var userRoot = ResolveFolder(_userViewsPath).DeepCopy<Folder, UserRootFolder>();
        SetPrivateField(_libraryManager, "_userRootFolder", userRoot);

        Folder ResolveFolder(string path)
            => _libraryManager.ResolvePath(_fileSystem.GetDirectoryInfo(path)) as Folder
                ?? throw new InvalidOperationException($"Could not resolve {path}");
    }
}
