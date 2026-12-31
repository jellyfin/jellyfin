using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Emby.Naming.Video;
using Emby.Server.Implementations.Data;
using Emby.Server.Implementations.Library;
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
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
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
/// The services that a scan needs, without a server or a disk: the real library manager, provider manager and repositories, on an <see cref="InMemoryFileSystem"/> and an in-memory database.
/// </summary>
/// <remarks>
/// Entities reach their services through static properties, so only one host can be in use at a time.
/// </remarks>
internal sealed class ServerHost : IAsyncDisposable
{
    private readonly FixtureLibrary _library;
    private readonly InMemoryFileSystem _fileSystem = new();
    private readonly ErrorCollectingLoggerProvider _loggerProvider = new();

    // Every context has its own connection to the same database, because the scanner reads and writes at the same time.
    // The database is gone when the last connection closes, and this one stays open.
    private readonly SqliteConnection _connection = new($"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False");
    private readonly string _rootFolderPath = Path.Combine(FixtureLibrary.MemoryRoot, "config", "root");
    private readonly string _userViewsPath = Path.Combine(FixtureLibrary.MemoryRoot, "config", "root", "default");
    private readonly ServiceProvider _services;
    private readonly LibraryManager _libraryManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="ServerHost"/> class.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="configure">Adds or replaces services.</param>
    public ServerHost(FixtureLibrary library, Action<IServiceCollection>? configure = null)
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
    /// Stores the library itself, without anything in it.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public Task AddLibraryFoldersAsync(CancellationToken cancellationToken) => _libraryManager.ValidateTopLibraryFolders(cancellationToken);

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

        var configuration = new ServerConfiguration();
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
        // Without a context factory of its own, so that the end of a scan does not checkpoint a database that a test is disposing of.
        services.AddSingleton<IJellyfinDatabaseProvider>(databaseProvider);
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
        services.AddSingleton<IBaseItemManager, BaseItemManager>();
        services.AddSingleton<IMemoryCache>(_ => new MemoryCache(new MemoryCacheOptions()));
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

        return services.BuildServiceProvider();
    }

    private static void AddMock<T>(IServiceCollection services)
        where T : class
    {
        services.AddSingleton(Mock.Of<T>());
        services.AddSingleton(p => new Lazy<T>(p.GetRequiredService<T>));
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
        Episode.MediaEncoder = _services.GetRequiredService<IMediaEncoder>();
        UserView.TVSeriesManager = _services.GetRequiredService<ITVSeriesManager>();
        Video.RecordingsManager = _services.GetRequiredService<IRecordingsManager>();

        // Library options are cached statically by path, and another host may have used the same paths.
        CollectionFolder.OnCollectionFolderChange();
    }

    private void AddParts()
    {
        IMetadataProvider[] metadataProviders =
        [
            new InMemoryMetadataProvider<Movie>(_library),
            new InMemoryMetadataProvider<Series>(_library),
            new InMemoryMetadataProvider<Episode>(_library),
            new InMemoryMetadataProvider<MusicArtist>(_library),
            new InMemoryMetadataProvider<MusicAlbum>(_library),
            new InMemoryMetadataProvider<Audio>(_library),
            new InMemoryMetadataProvider<BoxSet>(_library),
            .. _services.GetServices<IMetadataProvider>()
        ];
        _services.GetRequiredService<IProviderManager>().AddParts(_services.GetServices<IImageProvider>(), metadataProviders, _services.GetServices<IMetadataSaver>(), [], []);
    }

    /// <summary>
    /// Creates the two root folders, as the library manager does on first use, except that it also creates them on the disk.
    /// </summary>
    private void AddRootFolders()
    {
        _fileSystem.AddDirectory(_rootFolderPath);
        SetPrivateField(_libraryManager, "_rootFolder", CreateFolder<AggregateFolder>(_rootFolderPath));
        SetPrivateField(_libraryManager, "_userRootFolder", CreateFolder<UserRootFolder>(_userViewsPath));

        T CreateFolder<T>(string path)
            where T : Folder, new()
            => new() { Id = _libraryManager.GetNewItemId(path, typeof(T)), Path = path, Name = Path.GetFileName(path), DateCreated = InMemoryFileSystem.Timestamp, DateModified = InMemoryFileSystem.Timestamp };
    }
}
