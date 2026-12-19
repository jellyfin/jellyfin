using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Emby.Naming.TV;
using Emby.Naming.Video;
using Emby.Server.Implementations.Library;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Aggregation.Stored;
using Jellyfin.Scanner.Enrichment;
using Jellyfin.Scanner.Enrichment.Ambiguity;
using Jellyfin.Scanner.Identification;
using Jellyfin.Scanner.Identification.Sidecars;
using Jellyfin.Scanner.Tests.Aggregation;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.FileScan;
using MediaBrowser.Controller;
using MediaBrowser.Controller.BaseItemManager;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.Manager;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// Runs Stage 3 as the server registers it, and the metadata services of the legacy scanner, with the same providers and files.
/// </summary>
/// <remarks>
/// Entities reach their services through static properties, so tests that use this belong to the <see cref="LegacyScannerTests"/>
/// collection.
/// </remarks>
internal sealed class EnrichmentHost : IDisposable
{
    public const string LibraryPath = "/media/library";

    private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);
    private readonly ErrorCollectingLoggerProvider _loggerProvider = new();
    private readonly IProviderManager _providerManager;
    private readonly ServiceProvider _services;

    /// <summary>
    /// Initializes a new instance of the <see cref="EnrichmentHost"/> class.
    /// </summary>
    /// <param name="providers">The metadata and image providers.</param>
    /// <param name="providerTypes">Types of further providers, which get the services of the host.</param>
    /// <param name="configure">Adds further services.</param>
    public EnrichmentHost(IEnumerable<object>? providers = null, IEnumerable<Type>? providerTypes = null, Action<IServiceCollection>? configure = null)
    {
        FileSystem.AddDirectory(LibraryPath);
        SetUpLibraryManager();

        var appPaths = new Mock<IServerApplicationPaths>();
        appPaths.SetReturnsDefault("/server/unused");
        appPaths.Setup(p => p.DataPath).Returns("/server/data");
        appPaths.Setup(p => p.InternalMetadataPath).Returns("/server/metadata");

        var configurationManager = new Mock<IServerConfigurationManager>();
        configurationManager.Setup(c => c.Configuration).Returns(Configuration);
        configurationManager.Setup(c => c.CommonConfiguration).Returns(Configuration);
        configurationManager.Setup(c => c.GetConfiguration("metadata")).Returns(MetadataConfiguration);
        configurationManager.Setup(c => c.GetConfiguration("scanner")).Returns(ScannerOptions);
        configurationManager.Setup(c => c.ApplicationPaths).Returns(appPaths.Object);

        // Used by the legacy scanner only.
        ItemRepository.Setup(r => r.ItemExistsAsync(It.IsAny<Guid>())).ReturnsAsync(true);
        ItemRepository.Setup(r => r.GetItemList(It.IsAny<InternalItemsQuery>())).Returns([]);

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(_loggerProvider));
        services.AddSingleton<IFileSystem>(FileSystem);
        services.AddSingleton(appPaths.Object);
        services.AddSingleton(configurationManager.Object);
        services.AddSingleton(Library.Object);
        services.AddSingleton<IKnownItemIndex>(Library.KnownItems);
        services.AddSingleton(ItemRepository.Object);
        services.AddSingleton<NamingOptions>();
        services.AddSingleton<VideoListResolver>();
        services.AddSingleton<IBaseItemManager, BaseItemManager>();
        services.AddSingleton<IMemoryCache>(_ => new MemoryCache(new MemoryCacheOptions()));
        services.AddSingleton(Mock.Of<IImageProcessor>(p => p.SupportedInputFormats == new[] { "jpg", "jpeg", "png" }));
        services.AddSingleton(CreateLocalization());
        services.AddSingleton(Mock.Of<IHttpClientFactory>());
        services.AddSingleton(Mock.Of<ISubtitleManager>());
        services.AddSingleton(Mock.Of<ILyricManager>());
        services.AddSingleton(Mock.Of<ILibraryMonitor>());
        services.AddSingleton(Mock.Of<IMediaSegmentManager>());
        services.AddSingleton(Mock.Of<ISimilarItemsManager>());
        services.AddSingleton(Mock.Of<IExternalDataManager>());
        services.AddSingleton(Mock.Of<IPathManager>());
        services.AddSingleton(MediaEncoder.Object);
        services.AddSingleton(MediaSourceManager.Object);
        services.AddSingleton(Mock.Of<IBlurayExaminer>());

        // Only for the constructors of providers. Every use fails.
        services.AddSingleton(new Mock<IChapterManager>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IMediaStreamRepository>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IMediaAttachmentRepository>(MockBehavior.Strict).Object);
        services.AddSingleton<IProviderManager, ProviderManagerWithoutDisk>();
        configure?.Invoke(services);
        services.AddScanner();
        services.AddSingleton(new SidecarHintReader(p => _texts.GetValueOrDefault(p, string.Empty), NullLogger<SidecarHintReader>.Instance));
        _services = services.BuildServiceProvider();

        _providerManager = _services.GetRequiredService<IProviderManager>();
        SetStaticProperties();

        var metadataServices = typeof(ProviderManager).Assembly.GetExportedTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(IMetadataService)))
            .Select(t => (IMetadataService)ActivatorUtilities.CreateInstance(_services, t));
        var allProviders = (providers ?? []).Concat((providerTypes ?? []).Select(t => ActivatorUtilities.CreateInstance(_services, t))).ToList();
        _providerManager.AddParts(allProviders.OfType<IImageProvider>(), metadataServices, allProviders.OfType<IMetadataProvider>(), [], [], []);
    }

    public InMemoryFileSystem FileSystem { get; } = new();

    public InMemoryLibraryManager Library { get; } = new();

    public Mock<IItemRepository> ItemRepository { get; } = new(MockBehavior.Strict);

    public Mock<IMediaEncoder> MediaEncoder { get; } = new();

    public Mock<IMediaSourceManager> MediaSourceManager { get; } = new();

    public ServerConfiguration Configuration { get; } = new();

    public MetadataConfiguration MetadataConfiguration { get; } = new();

    public ScannerOptions ScannerOptions { get; } = new();

    public LibraryOptions LibraryOptions { get; } = new() { SeasonZeroDisplayName = "Specials" };

    /// <summary>
    /// Gets everything that was written to the database.
    /// </summary>
    public ConcurrentQueue<string> Writes { get; } = new();

    /// <summary>
    /// Gets the people that the legacy scanner stored last.
    /// </summary>
    public IReadOnlyList<PersonInfo>? StoredPeople { get; private set; }

    public IReadOnlyCollection<string> Errors => _loggerProvider.Errors;

    public IReadOnlyList<(ImageType Type, string Source)> SavedImages => ((ProviderManagerWithoutDisk)_providerManager).SavedImages;

    /// <summary>
    /// Forgets what the legacy scanner has written so far.
    /// </summary>
    public void ClearWrites()
    {
        Writes.Clear();
        StoredPeople = null;
    }

    public T GetService<T>()
        where T : notnull
        => _services.GetRequiredService<T>();

    public void Dispose()
    {
        _services.Dispose();
        _loggerProvider.Dispose();
    }

    /// <summary>
    /// Creates an item for a file of the library, which is added to the file system.
    /// </summary>
    /// <typeparam name="T">The type of the item.</typeparam>
    /// <param name="relativePath">The path.</param>
    /// <param name="configure">Sets further values.</param>
    /// <returns>The item, as Stage 2.5 would return it.</returns>
    public T CreateItem<T>(string relativePath, Action<T>? configure = null)
        where T : BaseItem, new()
    {
        var path = LibraryPath + "/" + relativePath;
        var item = new T { Path = path, Name = Path.GetFileNameWithoutExtension(path), Id = InMemoryLibraryManager.GetId(path, typeof(T)) };
        if (item.IsFolder)
        {
            FileSystem.AddDirectory(path);
        }
        else
        {
            FileSystem.AddFile(path);
        }

        configure?.Invoke(item);
        return item;
    }

    /// <summary>
    /// Describes an item the way Stage 2.5 does.
    /// </summary>
    /// <param name="item">The item. A stored container is expected to have its stored values already.</param>
    /// <param name="change">What changed about the file, or the container.</param>
    /// <param name="containers">The containers of the item, the innermost first.</param>
    /// <returns>The identified item.</returns>
    public static IdentifiedItem Identify(BaseItem item, FileChangeKind change = FileChangeKind.New, params BaseItem[] containers)
    {
        Guid? existingId = change == FileChangeKind.New ? null : item.Id;
        var containerInfos = containers.Select(c => CreateContainer(c, null)).ToList();
        if (containers.Length > 0)
        {
            item.ParentId = containers[0].Id;
        }

        if (item is IItemByName and not MusicArtist)
        {
            return new IdentifiedItem { Item = item, ExistingItemId = existingId };
        }

        if (item.IsFolder)
        {
            return new IdentifiedItem { Item = item, Container = CreateContainer(item, existingId), Containers = containerInfos, ExistingItemId = existingId };
        }

        var file = new ScannedFile { Path = item.Path, LibraryId = Guid.Empty, ChangeKind = change, KnownItemId = existingId };
        var candidate = new IdentificationCandidate { Kind = MediaKind.Video };
        return new IdentifiedItem
        {
            Item = item,
            Identification = new IdentificationResult { File = file, Candidates = [candidate] },
            Candidate = candidate,
            Containers = containerInfos,
            ExistingItemId = existingId
        };

        static ContainerInfo CreateContainer(BaseItem container, Guid? existingId)
            => new() { Key = ContainerKey.FromPath(ContainerKind.Folder, container.Path), Item = container, ExistingItemId = existingId };
    }

    /// <summary>
    /// Gets the image providers for an item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>The providers.</returns>
    public IReadOnlyList<IImageProvider> GetImageProviders(BaseItem item)
        => _providerManager.GetImageProviders(item, new ImageRefreshOptions(new DirectoryService(FileSystem))).ToList();

    public EnrichmentOptions CreateOptions(ScanRefreshOptions? refreshOptions = null)
        => new()
        {
            LibraryOptions = LibraryOptions,
            RefreshOptions = refreshOptions ?? ScanRefreshOptions.Default
        };

    public ScanContext CreateContext(CollectionType? collectionType = null)
        => ScanContextFactory.Create(FileSystem, LibraryPath, collectionType, scope: GetService<FileScanScopeFactory>().Create(Guid.NewGuid()));

    /// <summary>
    /// Runs Stage 3.
    /// </summary>
    /// <param name="item">What Stage 2.5 found.</param>
    /// <param name="options">The options, or <c>null</c> for those of a normal scan.</param>
    /// <param name="context">The scan that the item belongs to, or <c>null</c> for a new one.</param>
    /// <returns>The result.</returns>
    public async Task<EnrichedItem> EnrichAsync(IdentifiedItem item, EnrichmentOptions? options = null, ScanContext? context = null)
    {
        var result = await GetService<EnrichmentRunner>().EnrichAsync(item, context ?? CreateContext(), options ?? CreateOptions(), CancellationToken.None);

        // The runner logs a failure and carries on.
        var errors = string.Join(Environment.NewLine, Errors.Where(e => e.Contains(nameof(EnrichmentRunner), StringComparison.Ordinal)));
        Assert.True(errors.Length == 0, errors);
        return Assert.IsType<EnrichedItem>(result);
    }

    /// <summary>
    /// Adds a text file to the library.
    /// </summary>
    /// <param name="relativePath">The path.</param>
    /// <param name="content">The content.</param>
    public void AddText(string relativePath, string content)
    {
        FileSystem.AddFile(LibraryPath + "/" + relativePath);
        _texts[LibraryPath + "/" + relativePath] = content;
    }

    /// <summary>
    /// Runs Stage 1, Stage 2 and the check of files that could be more than one thing.
    /// </summary>
    /// <param name="collectionType">The type of the library.</param>
    /// <param name="options">The options, or <c>null</c> for those of a normal scan.</param>
    /// <returns>The files that are items.</returns>
    public async Task<(ScanContext Context, List<IdentificationResult> Results)> IdentifyAsync(CollectionType? collectionType, EnrichmentOptions? options = null)
    {
        var context = CreateContext(collectionType);
        var results = new List<IdentificationResult>();
        await foreach (var file in GetService<IFileScanProvider>().ScanAsync(context.Root, context, CancellationToken.None))
        {
            if (await GetService<ClassificationRunner>().ClassifyAsync(file, context, CancellationToken.None) is { Candidates.Count: > 0 } result)
            {
                results.Add(await GetService<AmbiguityResolver>().ResolveAsync(result, context, options ?? CreateOptions(), CancellationToken.None));
            }
        }

        return (context, results.OrderBy(r => r.File.Path, StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// Runs all stages up to the third: series before their seasons and episodes, other containers after what is in them.
    /// </summary>
    /// <param name="collectionType">The type of the library.</param>
    /// <returns>The items, ordered by path.</returns>
    public async Task<List<EnrichedItem>> ScanAsync(CollectionType? collectionType)
    {
        var (context, results) = await IdentifyAsync(collectionType);
        var builder = GetService<IdentifiedItemBuilder>();
        var files = new List<IdentifiedItem>();
        foreach (var result in results)
        {
            if (await builder.BuildAsync(result, context, CancellationToken.None) is { } file)
            {
                files.Add(file);
            }
        }

        var enriched = new List<EnrichedItem>();
        var containers = context.Scope.GetContainers().Select(c => IdentifiedItemBuilder.BuildContainer(c, context.Scope)).ToList();
        foreach (var item in containers.Where(c => c.Item is Series).Concat(containers.Where(c => c.Item is Season)).Concat(files))
        {
            await AddAsync(item);
        }

        foreach (var container in containers.Where(c => c.Item is not (Series or Season)).OrderByDescending(c => c.Containers.Count))
        {
            await AddAsync(container);
        }

        return enriched.OrderBy(e => e.Item.Path, StringComparer.Ordinal).ToList();

        async Task AddAsync(IdentifiedItem item)
        {
            // The real cache can drop everything at any time.
            Library.Cache.Clear();
            enriched.Add(await EnrichAsync(item, context: context));
        }
    }

    /// <summary>
    /// Runs the metadata service of the legacy scanner.
    /// </summary>
    /// <param name="item">The item, which is updated.</param>
    /// <param name="refreshOptions">The options, or <c>null</c> for those of a normal scan.</param>
    /// <returns>A task.</returns>
    public async Task RefreshLegacyAsync(BaseItem item, ScanRefreshOptions? refreshOptions = null)
    {
        refreshOptions ??= ScanRefreshOptions.Default;
        await _providerManager.RefreshSingleItem(
            item,
            new MetadataRefreshOptions(new DirectoryService(FileSystem))
            {
                MetadataRefreshMode = refreshOptions.MetadataRefreshMode,
                ImageRefreshMode = refreshOptions.ImageRefreshMode,
                ReplaceAllMetadata = refreshOptions.ReplaceAllMetadata,
                ReplaceAllImages = refreshOptions.ReplaceAllImages,
                RemoveOldMetadata = refreshOptions.ReplaceAllMetadata
            },
            CancellationToken.None);
    }

    private static ILocalizationManager CreateLocalization()
    {
        var localization = new Mock<ILocalizationManager>();
        localization.Setup(l => l.GetLocalizedString(It.IsAny<string>())).Returns((string key) => key);
        localization.Setup(l => l.GetServerLocalizedString(It.IsAny<string>())).Returns((string key) => key == "NameSeasonNumber" ? "Season {0}" : key);
        return localization.Object;
    }

    private static ItemLookupInfo ParseName(string name)
    {
        var result = VideoResolver.CleanDateTime(name, new NamingOptions());
        return new ItemLookupInfo { Name = result.Name, Year = result.Year };
    }

    private void SetUpLibraryManager()
    {
        var mock = Library.Mock;

        // Reads.
        mock.Setup(m => m.GetItemById(It.IsAny<Guid>())).Returns((Guid id) => Library.Cache.GetValueOrDefault(id) ?? Library.Items.Find(i => i.Id.Equals(id)));
        mock.Setup(m => m.GetPerson(It.IsAny<string>())).Returns((string name) => Library.Items.OfType<Person>().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
        mock.Setup(m => m.GetPersonId(It.IsAny<string>())).Returns((string name) => Library.Items.OfType<Person>().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Id ?? Guid.NewGuid());
        mock.Setup(m => m.GetPeople(It.IsAny<BaseItem>())).Returns((BaseItem item) => Library.People.GetValueOrDefault(item.Id, []));
        mock.Setup(m => m.GetLibraryOptions(It.IsAny<BaseItem>())).Returns(LibraryOptions);
        mock.Setup(m => m.GetCollectionFolders(It.IsAny<BaseItem>())).Returns([]);
        mock.Setup(m => m.GetLocalAlternateVersionIds(It.IsAny<Video>())).Returns([]);
        mock.Setup(m => m.GetLinkedAlternateVersions(It.IsAny<Video>())).Returns([]);

        mock.Setup(m => m.GetUserRootFolder()).Returns(new Folder { Children = [] });
        mock.Setup(m => m.GetArtist(It.IsAny<string>(), It.IsAny<DtoOptions>())).Returns((string name, DtoOptions _) => Library.Items.OfType<MusicArtist>().FirstOrDefault(a => a.Name == name)!);
        mock.Setup(m => m.ParseName(It.IsAny<string>())).Returns((string name) => ParseName(name));
        mock.Setup(m => m.GetSeasonNumberFromPath(It.IsAny<string>(), It.IsAny<Guid?>()))
            .Returns((string path, Guid? _) => SeasonPathParser.Parse(path, Path.GetDirectoryName(path), true, true).SeasonNumber);

        // The real one takes the numbers from the path, which Stage 2 has done already.
        mock.Setup(m => m.FillMissingEpisodeNumbersFromPath(It.IsAny<Episode>(), It.IsAny<bool>())).Returns(false);

        // Not a write. The real one ignores everything else.
        mock.Setup(m => m.RegisterItem(It.Is<BaseItem>(i => i.IsFolder || i is Video || i is MusicArtist))).Callback((BaseItem item) => Library.Cache[item.Id] = item);

        // Writes, which only the legacy scanner may do.
        mock.Setup(m => m.UpdateItemAsync(It.IsAny<BaseItem>(), It.IsAny<BaseItem>(), It.IsAny<ItemUpdateType>(), It.IsAny<CancellationToken>()))
            .Callback((BaseItem item, BaseItem _, ItemUpdateType _, CancellationToken _) => Writes.Enqueue($"Item {item.Name}"))
            .Returns(Task.CompletedTask);
        mock.Setup(m => m.UpdatePeopleAsync(It.IsAny<BaseItem>(), It.IsAny<IReadOnlyList<PersonInfo>>(), It.IsAny<CancellationToken>()))
            .Callback((BaseItem item, IReadOnlyList<PersonInfo> people, CancellationToken _) => StorePeople(item, people))
            .Returns(Task.CompletedTask);
        mock.Setup(m => m.UpdatePeople(It.IsAny<BaseItem>(), It.IsAny<List<PersonInfo>>()))
            .Callback((BaseItem item, List<PersonInfo> people) => StorePeople(item, people));

        mock.Setup(m => m.ReattachUserDataAsync(It.IsAny<BaseItem>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        void StorePeople(BaseItem item, IReadOnlyList<PersonInfo> people)
        {
            Writes.Enqueue($"People of {item.Name}");
            StoredPeople = people;
        }
    }

    private void SetStaticProperties()
    {
        BaseItem.ConfigurationManager = GetService<IServerConfigurationManager>();
        BaseItem.FileSystem = FileSystem;
        BaseItem.ItemRepository = ItemRepository.Object;
        BaseItem.LibraryManager = Library.Object;
        BaseItem.LocalizationManager = GetService<ILocalizationManager>();
        BaseItem.Logger = GetService<ILogger<BaseItem>>();
        BaseItem.MediaSourceManager = MediaSourceManager.Object;
        BaseItem.ProviderManager = _providerManager;
        Video.RecordingsManager = Mock.Of<IRecordingsManager>();
        Episode.MediaEncoder = GetService<IMediaEncoder>();
    }
}
