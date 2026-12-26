using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ATL;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Enrichment;
using Jellyfin.Scanner.Enrichment.Ambiguity;
using Jellyfin.Scanner.FileScan.Delta;
using Jellyfin.Scanner.Identification;
using Jellyfin.Scanner.Identification.Folders;
using Jellyfin.Scanner.Identification.Sidecars;
using Jellyfin.Scanner.Identification.Tags;
using Jellyfin.Scanner.Identification.Video;
using Jellyfin.Scanner.Orchestration.Pipeline;
using Jellyfin.Scanner.Persistence;
using Jellyfin.Scanner.Persistence.Deletion;
using Jellyfin.Scanner.Persistence.Savers;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.FileScan;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// Runs all stages of the scanner on the real library manager and repositories, with files and a database in memory.
/// </summary>
/// <remarks>
/// Entities reach their services through static properties, so tests that use this belong to the <see cref="ServerHostTests"/>
/// collection.
/// </remarks>
internal sealed class PersistenceHost : IAsyncDisposable
{
    private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);
    private readonly FixtureLibrary _library;
    private readonly ServerHost _host;

    private PersistenceHost(FixtureLibrary library, Action<IServiceCollection>? configure)
    {
        _library = library;
        _host = new ServerHost(library, services =>
        {
            services.AddSingleton(ImageEncoder.Object);
            services.AddSingleton(Mock.Of<MediaBrowser.Model.MediaInfo.IBlurayExaminer>());
            configure?.Invoke(services);
            services.AddScanner();
            services.AddSingleton(CreateSaveQueue);
            services.AddSingleton<IScanAggregator>(Plans);
            services.AddSingleton<PersistenceExecutor>();
            services.AddSingleton<IPersistenceExecutor>(p =>
            {
                Plans.Executor ??= p.GetRequiredService<PersistenceExecutor>();
                return Plans;
            });
            services.AddSingleton(new SidecarHintReader(ReadText, NullLogger<SidecarHintReader>.Instance));
            services.AddSingleton(new AudioTagReader(OpenTrack, NullLogger<AudioTagReader>.Instance));
            services.AddSingleton(p => new VideoTypeReader(p.GetRequiredService<FolderReader>(), DiscImages.GetValueOrDefault, NullLogger<VideoTypeReader>.Instance));
        });
        GetService<ItemFileCleaner>().DeleteFolder = DeletedFolders.Add;
        GetService<VersionImages>().CopyFile = (source, destination) =>
        {
            var file = FileSystem.GetFileInfo(source);
            FileSystem.AddFile(destination, file.Length, file.LastWriteTimeUtc);
        };

        // They do not change, and would be in the way of what a test looks for in the plans and events.
        GetService<ScanLibraries>().UpdateLibraryFolders = _ => Task.CompletedTask;

        LibraryManager.ItemAdded += (_, e) => Events.Add($"Added {GetName(e.Item)}");
        LibraryManager.ItemUpdated += (_, e) => Events.Add($"Updated {GetName(e.Item)}");
        LibraryManager.ItemRemoved += (_, e) => Events.Add($"Removed {GetName(e.Item)}");
    }

    public FixtureLibrary Library => _library;

    public ILibraryManager LibraryManager => _host.LibraryManager;

    public InMemoryFileSystem FileSystem => _host.FileSystem;

    public Guid LibraryId => _host.LibraryId;

    /// <summary>
    /// Gets what was read from the database in the last scan.
    /// </summary>
    public QueryCounter Queries => _host.Queries;

    public ScannerOptions ScannerOptions => _host.ScannerOptions;

    /// <summary>
    /// Gets what was written in the last scan.
    /// </summary>
    public RecordingExecutor Plans { get; } = new();

    /// <summary>
    /// Gets the result of the last scan.
    /// </summary>
    public ScanResult? LastScan { get; private set; }

    public ILibraryScanner Scanner => GetService<ILibraryScanner>();

    public Mock<IImageEncoder> ImageEncoder { get; } = new();

    /// <summary>
    /// Gets the files that Stage 2 has opened to read their tags.
    /// </summary>
    public ConcurrentQueue<string> OpenedSongs { get; } = new();

    /// <summary>
    /// Gets the content of songs, by path. Others have no tags.
    /// </summary>
    public Dictionary<string, byte[]> Songs { get; } = [];

    /// <summary>
    /// Gets the metadata files that Stage 2 has opened.
    /// </summary>
    public ConcurrentQueue<string> OpenedTexts { get; } = new();

    /// <summary>
    /// Gets what is in the images of discs, by path.
    /// </summary>
    public Dictionary<string, IsoType?> DiscImages { get; } = [];

    /// <summary>
    /// Gets the events the library manager raised, in order.
    /// </summary>
    public List<string> Events { get; } = [];

    /// <summary>
    /// Gets the folders of the server that would have been deleted.
    /// </summary>
    public List<string> DeletedFolders { get; } = [];

    /// <summary>
    /// Gets what was logged as an error.
    /// </summary>
    public IReadOnlyCollection<string> Errors => _host.Errors;

    public static async Task<PersistenceHost> CreateAsync(FixtureLibrary library, Action<IServiceCollection>? configure = null)
    {
        var host = new PersistenceHost(library, configure);
        await host._host.AddLibraryFoldersAsync(CancellationToken.None);
        host.Events.Clear();
        host.Plans.Clear();
        return host;
    }

    public T GetService<T>()
        where T : notnull
        => _host.GetService<T>();

    /// <summary>
    /// Creates the cache of a scan.
    /// </summary>
    /// <returns>The cache, without anything in it.</returns>
    public FileScanScope CreateScope() => GetService<FileScanScopeFactory>().Create(Guid.NewGuid());

    public JellyfinDbContext CreateDbContext() => GetService<IDbContextFactory<JellyfinDbContext>>().CreateDbContext();

    public string GetPath(string relativePath) => _library.GetFullPath(relativePath);

    public void AddFile(string relativePath, long length = 1024) => FileSystem.AddFile(GetPath(relativePath), length);

    /// <summary>
    /// Adds an NFO file. Stage 2 reads it. The metadata that a provider would read in Stage 3 comes from the <see cref="Library"/>.
    /// </summary>
    /// <param name="relativePath">The path.</param>
    /// <param name="content">The content.</param>
    public void AddText(string relativePath, string content)
    {
        AddFile(relativePath);
        _texts[GetPath(relativePath)] = content;
    }

    public void Move(string source, string destination) => FileSystem.Move(GetPath(source), GetPath(destination));

    public void Remove(string relativePath) => FileSystem.Remove(GetPath(relativePath));

    /// <summary>
    /// Runs a scan of the library.
    /// </summary>
    /// <param name="mode">The mode. Only new and changed files are looked at, unless it is a full scan.</param>
    /// <returns>What was written for the items, as if it was one plan, followed by what was written at the end of the scan.</returns>
    public Task<IReadOnlyList<PersistenceResult>> ScanAsync(ScanMode mode = ScanMode.ScanChanged) => ScanAsync(new ScanRequest { Mode = mode });

    /// <summary>
    /// Runs a scan.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>What was written for the items, as if it was one plan, followed by what was written at the end of the scan.</returns>
    public async Task<IReadOnlyList<PersistenceResult>> ScanAsync(ScanRequest request)
    {
        Events.Clear();
        DeletedFolders.Clear();
        Plans.Clear();
        Queries.Clear();
        LastScan = await GetService<ILibraryScanner>().RunAsync(request, null, CancellationToken.None);

        Assert.True(Errors.Count == 0, string.Join(Environment.NewLine, Errors));
        Assert.Equal((ScanStatus.Completed, null), (LastScan.Status, LastScan.Error));
        Assert.All(Plans.Results, r => Assert.True(r.Committed, r.Error?.ToString()));

        var items = Plans.Results.Take(Plans.EndOfItems ?? Plans.Results.Count).ToList();
        var combined = new PersistenceResult
        {
            Plan = new PersistencePlan
            {
                LibraryId = LibraryId,
                CorrelationId = request.CorrelationId,
                SubtreeRoot = items.Count == 1 ? items[0].Plan.SubtreeRoot : null,
                Operations = items.SelectMany(r => r.Plan.Operations).ToList(),
                FollowUpJobs = items.SelectMany(r => r.Plan.FollowUpJobs).ToList()
            },
            Committed = true,
            QueuedJobs = items.Sum(r => r.QueuedJobs),
            Inserted = items.SelectMany(r => r.Inserted).ToList(),
            Updated = items.SelectMany(r => r.Updated).ToList(),
            Moved = items.SelectMany(r => r.Moved).ToList(),
            Deleted = items.SelectMany(r => r.Deleted).ToList()
        };
        return [combined, .. Plans.Results.Skip(items.Count)];
    }

    /// <summary>
    /// Runs the stages up to the third.
    /// </summary>
    /// <param name="mode">The mode.</param>
    /// <returns>What Stage 4 gets.</returns>
    public async Task<(PersistenceInput Input, ScanRequest Request)> CreateInputAsync(ScanMode mode = ScanMode.ScanChanged)
    {
        var context = ScanContextFactory.Create(
            FileSystem,
            _library.RootPath,
            _library.CollectionType,
            mode,
            scope: CreateScope(),
            libraryId: LibraryId);
        var options = new EnrichmentOptions
        {
            LibraryOptions = LibraryManager.GetLibraryOptions(LibraryManager.GetItemById(LibraryId)!),
            RefreshOptions = ScanRefreshOptions.Default
        };

        var removed = new List<ScannedFile>();
        var files = new List<IdentifiedItem>();
        var found = GetService<IFileScanProvider>().ScanAsync(context.Root, context, CancellationToken.None);
        await foreach (var file in GetService<ChangeDetector>().DetectAsync(found, context, CancellationToken.None))
        {
            if (file.ChangeKind == FileChangeKind.Removed)
            {
                removed.Add(file);
            }
            else if (file.ChangeKind != FileChangeKind.Unchanged
                && await GetService<ClassificationRunner>().ClassifyAsync(file, context, CancellationToken.None) is { Candidates.Count: > 0 } result)
            {
                result = await GetService<AmbiguityResolver>().ResolveAsync(result, context, options, CancellationToken.None);
                if (await GetService<IdentifiedItemBuilder>().BuildAsync(result, context, CancellationToken.None) is { } item)
                {
                    files.Add(item);
                }
            }
        }

        var containers = context.Scope.GetContainers()
            .Select(c => IdentifiedItemBuilder.BuildContainer(c, context.Scope))
            .OrderBy(c => c.Containers.Count)
            .ToList();
        var enriched = new Dictionary<BaseItem, EnrichedItem>();
        foreach (var item in containers.Where(c => c.Item is Series)
            .Concat(containers.Where(c => c.Item is Season))
            .Concat(files)
            .Concat(containers.Where(c => c.Item is not (Series or Season)).Reverse()))
        {
            enriched[item.Item] = Assert.IsType<EnrichedItem>(await GetService<EnrichmentRunner>().EnrichAsync(item, context, options, CancellationToken.None));
        }

        var input = new PersistenceInput
        {
            LibraryId = LibraryId,
            Containers = containers.Select(c => enriched[c.Item]).ToList(),
            Items = files.Select(f => enriched[f.Item]).ToList(),
            RemovedFiles = removed
        };
        return (input, context.Request);
    }

    /// <summary>
    /// Gets what is stored, with the owned items and the versions.
    /// </summary>
    /// <returns>The items, without those of the library itself.</returns>
    public IReadOnlyList<BaseItem> GetItems()
        => GetService<IItemRepository>()
            .GetItemList(new InternalItemsQuery
            {
                IncludeOwnedItems = true,
                IncludeAlternateVersions = true,
                GroupByPresentationUniqueKey = false,
                DtoOptions = new DtoOptions(true)
            })
            .Where(i => i is not (AggregateFolder or UserRootFolder or CollectionFolder) && i.Path != _library.RootPath)
            .ToList();

    /// <summary>
    /// Gets the stored item with a path.
    /// </summary>
    /// <typeparam name="T">The type of the item.</typeparam>
    /// <param name="relativePath">The path.</param>
    /// <returns>The item.</returns>
    public T GetItem<T>(string relativePath)
        where T : BaseItem
        => Assert.IsType<T>(Assert.Single(GetItems(), i => i.Path == GetPath(relativePath)));

    /// <summary>
    /// Stores that a user has seen an item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>A task.</returns>
    public async Task SetPlayedAsync(BaseItem item)
    {
        await using var context = CreateDbContext();
        var user = new User("user", "provider", "provider");
        context.Users.Add(user);
        context.UserData.AddRange(item.GetUserDataKeys().Select(key => new UserData
        {
            ItemId = item.Id,
            Item = null,
            UserId = user.Id,
            User = null,
            CustomDataKey = key,
            Played = true,
            PlayCount = 3
        }));
        await context.SaveChangesAsync();
    }

    /// <summary>
    /// Checks whether the user has seen an item, the way the server looks it up.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns><c>true</c> if they have.</returns>
    public bool IsPlayed(BaseItem item)
    {
        using var context = CreateDbContext();
        var rows = context.UserData.Where(u => u.ItemId.Equals(item.Id)).ToList();
        return item.GetUserDataKeys().Any(key => rows.Exists(r => r.CustomDataKey == key && r.Played && r.PlayCount == 3));
    }

    /// <summary>
    /// Stores changes to items, as if somebody edited them.
    /// </summary>
    /// <param name="items">The items.</param>
    public void Save(params BaseItem[] items)
    {
        GetService<IItemPersistenceService>().SaveItems(items, CancellationToken.None);
        foreach (var item in items)
        {
            LibraryManager.UnregisterItem(item.Id);
        }
    }

    /// <summary>
    /// Describes the stored items.
    /// </summary>
    /// <returns>The descriptions.</returns>
    public IReadOnlyList<string> GetSnapshot() => LibrarySnapshot.Create(LibraryManager, _library);

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private Track OpenTrack(string path)
    {
        OpenedSongs.Enqueue(path);
        return Songs.TryGetValue(path, out var content) ? new Track(new System.IO.MemoryStream(content), ".mp3") : new Track();
    }

    private string ReadText(string path)
    {
        OpenedTexts.Enqueue(path);
        return _texts.GetValueOrDefault(path, string.Empty);
    }

    // The library manager also measures the images, for which it looks for them on the disk.
    private static MetadataSaveQueue CreateSaveQueue(IServiceProvider services)
    {
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(m => m.RunMetadataSavers(It.IsAny<BaseItem>(), It.IsAny<ItemUpdateType>()))
            .Returns((BaseItem item, ItemUpdateType reason) => services.GetRequiredService<IProviderManager>().SaveMetadataAsync(item, reason));
        return new MetadataSaveQueue(libraryManager.Object, services.GetRequiredService<IItemRepository>(), NullLogger<MetadataSaveQueue>.Instance);
    }

    private string GetName(BaseItem item)
        => item.Path?.StartsWith(_library.RootPath + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal) == true
            ? item.Path[(_library.RootPath.Length + 1)..].Replace('\\', '/')
            : $"{item.GetType().Name} {item.Name}";
}
