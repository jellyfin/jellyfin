using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Aggregation.Containers;
using Jellyfin.Scanner.Aggregation.Stored;
using Jellyfin.Scanner.Enrichment;
using Jellyfin.Scanner.Enrichment.Ambiguity;
using Jellyfin.Scanner.Enrichment.Images;
using Jellyfin.Scanner.Enrichment.People;
using Jellyfin.Scanner.Enrichment.Probe;
using Jellyfin.Scanner.FileScan.Delta;
using Jellyfin.Scanner.FileScan.Ignore;
using Jellyfin.Scanner.Identification;
using Jellyfin.Scanner.Identification.Book;
using Jellyfin.Scanner.Identification.Folders;
using Jellyfin.Scanner.Identification.Music;
using Jellyfin.Scanner.Identification.Photo;
using Jellyfin.Scanner.Identification.Sidecars;
using Jellyfin.Scanner.Identification.Tags;
using Jellyfin.Scanner.Identification.Tv;
using Jellyfin.Scanner.Identification.Video;
using Jellyfin.Scanner.Orchestration.Modes;
using Jellyfin.Scanner.Orchestration.Pipeline;
using Jellyfin.Scanner.Orchestration.Progress;
using Jellyfin.Scanner.Orchestration.Queue;
using Jellyfin.Scanner.Persistence;
using Jellyfin.Scanner.Persistence.Deletion;
using Jellyfin.Scanner.Persistence.Events;
using Jellyfin.Scanner.Persistence.Planning;
using Jellyfin.Scanner.Persistence.Savers;
using Jellyfin.Scanner.Persistence.UserData;
using Jellyfin.Scanner.PostProcessing.Handlers.Audio;
using Jellyfin.Scanner.PostProcessing.Queue;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Controller.Scanning;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Jellyfin.Scanner;

/// <summary>
/// Registers the scanner with dependency injection.
/// </summary>
/// <remarks>
/// Registration is by convention, so stage cards only add classes:
/// <list type="bullet">
/// <item><description>Every concrete type in this assembly or in <c>exportedTypes</c> that implements one of
/// <see cref="ExtensionPoints"/> is registered as a singleton for that interface.</description></item>
/// <item><description>For each of <see cref="SingleServices"/>, the one concrete implementation in this assembly is
/// registered. Two implementations of the same service fail at startup.</description></item>
/// <item><description>Every <see cref="IResolverIgnoreRule"/> in <c>exportedTypes</c> is wrapped so that it also
/// applies.</description></item>
/// </list>
/// </remarks>
public static class ScannerServiceCollectionExtensions
{
    /// <summary>
    /// Gets the interfaces that can have any number of implementations, including from plugins.
    /// </summary>
    public static IReadOnlyList<Type> ExtensionPoints { get; } =
    [
        typeof(IScanIgnoreRule),
        typeof(IFileScanProvider),
        typeof(IFileClassificationProvider),
        typeof(IContainerResolver),
        typeof(IMetadataEnricher),
        typeof(IScanAggregator),
        typeof(IPostProcessingJobHandler)
    ];

    /// <summary>
    /// Gets the interfaces that have exactly one implementation, which must live in this assembly.
    /// </summary>
    public static IReadOnlyList<Type> SingleServices { get; } =
    [
        typeof(ILibraryScanner),
        typeof(IItemRefresher),
        typeof(IFileChangeQueue),
        typeof(IPersistencePlanner),
        typeof(IPersistenceExecutor),
        typeof(IPostProcessingQueue),
        typeof(IKnownFileIndex),
        typeof(IKnownItemIndex)
    ];

    /// <summary>
    /// Adds the scanner services.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="exportedTypes">Extension point implementations found outside this assembly, for example in plugins.</param>
    /// <returns>The same <paramref name="services"/>, for chaining.</returns>
    public static IServiceCollection AddScanner(this IServiceCollection services, IEnumerable<Type>? exportedTypes = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var ownTypes = GetConcreteTypes(typeof(ScannerServiceCollectionExtensions).Assembly);
        var otherTypes = (exportedTypes ?? []).Where(IsConcrete).Distinct().ToList();
        var candidates = ownTypes
            .Where(t => t != typeof(LegacyIgnoreRuleAdapter))
            .Concat(otherTypes)
            .Distinct()
            .ToList();

        foreach (var extensionPoint in ExtensionPoints)
        {
            foreach (var type in candidates.Where(t => extensionPoint.IsAssignableFrom(t)))
            {
                services.TryAddEnumerable(ServiceDescriptor.Singleton(extensionPoint, type));
            }
        }

        foreach (var type in otherTypes.Where(typeof(IResolverIgnoreRule).IsAssignableFrom))
        {
            services.AddSingleton<IScanIgnoreRule>(provider => new LegacyIgnoreRuleAdapter(
                (IResolverIgnoreRule)ActivatorUtilities.GetServiceOrCreateInstance(provider, type)));
        }

        foreach (var service in SingleServices)
        {
            var implementation = SelectSingleImplementation(service, ownTypes);
            if (implementation is not null)
            {
                services.TryAddSingleton(service, implementation);
            }
        }

        services.AddSingleton<ScanIgnoreRuleSet>();
        services.AddSingleton<ChangeDetector>();
        AddIdentification(services);
        AddAggregation(services);
        AddEnrichment(services);
        AddPersistence(services);
        AddPostProcessing(services);
        AddOrchestration(services);

        return services;
    }

    /// <summary>
    /// Finds the implementation of a single service.
    /// </summary>
    /// <param name="service">The service interface.</param>
    /// <param name="types">The concrete types to choose from.</param>
    /// <returns>The implementation, or <c>null</c> if there is none.</returns>
    internal static Type? SelectSingleImplementation(Type service, IReadOnlyCollection<Type> types)
    {
        var implementations = types.Where(service.IsAssignableFrom).ToList();
        if (implementations.Count > 1)
        {
            throw new InvalidOperationException(
                $"More than one implementation of {service.Name} found: {string.Join(", ", implementations.Select(t => t.FullName))}.");
        }

        return implementations.FirstOrDefault();
    }

    private static void AddIdentification(IServiceCollection services)
    {
        services.AddSingleton<ClassificationRunner>();
        services.AddSingleton<FolderReader>();
        services.AddSingleton<FolderChainReader>();
        services.AddSingleton<VideoFolderReader>();
        services.AddSingleton<BookFolderReader>();
        services.AddSingleton<EpisodeNameParser>();
        services.AddSingleton<TvContainers>();
        services.AddSingleton<PhotoRules>();
        services.AddSingleton<SidecarHintReader>();
        services.AddSingleton<AudioTagReader>();

        services.AddSingleton<IFolderRule, TvFolderRule>();
        services.AddSingleton<IFolderRule, MusicFolderRule>();
        services.AddSingleton<IFolderRule, PhotoFolderRule>();
        services.AddSingleton<IFolderRule, BookFolderRule>();
        services.AddSingleton<IFolderRule, VideoFolderRule>();
        services.AddSingleton<IFolderRule, BoxSetFolderRule>();
    }

    private static void AddAggregation(IServiceCollection services)
    {
        services.AddSingleton<FileScanScopeFactory>();
        services.AddSingleton<IdentifiedItemBuilder>();
        services.AddSingleton<CarrierFactory>();
        services.AddSingleton<CarrierInitializer>();
        services.AddSingleton<ExtraOwners>();
        services.AddSingleton<ContainerMetadataReader>();
        services.AddSingleton<ExistingContainerFinder>();
        services.AddSingleton<LibraryStructures>();
    }

    private static void AddEnrichment(IServiceCollection services)
    {
        services.AddSingleton<EnrichmentRunner>();
        services.AddSingleton<EnrichmentServices>();
        services.AddSingleton<StoredItemLoader>();
        services.AddSingleton<PreloadedItems>();
        services.AddSingleton<ProviderInvoker>();
        services.AddSingleton<ProviderThrottle>();
        services.AddSingleton<OtherFilesProber>();
        services.AddSingleton<ImageEnricher>();
        services.AddSingleton<PeopleEnricher>();
        services.AddSingleton<AmbiguityResolver>();

        // In the order they run.
        services.AddSingleton<IAmbiguityCheck, FolderCheck>();
        services.AddSingleton<IAmbiguityCheck, OnlineCheck>();
    }

    private static void AddPersistence(IServiceCollection services)
    {
        services.AddSingleton<PersistenceRunner>();
        services.AddSingleton<StoredItems>();
        services.AddSingleton<MoveMatcher>();
        services.AddSingleton<MovedItemUpdater>();
        services.AddSingleton<ContainerMatcher>();
        services.AddSingleton<ReferenceUpdater>();
        services.AddSingleton<VersionPlanner>();
        services.AddSingleton<DeletionPlanner>();
        services.AddSingleton<ItemFileCleaner>();
        services.AddSingleton<UserDataKeyReader>();
        services.AddSingleton<LibraryEventPublisher>();
        services.AddSingleton<MetadataSaveQueue>();
    }

    private static void AddPostProcessing(IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<JobStore>();
        services.AddSingleton<JobSchedule>();
        services.AddSingleton<JobSignal>();
        services.AddSingleton<JobProgress>();
        services.AddSingleton<JobRunner>();
        services.TryAddSingleton<ILoudnessMeter, LoudnessMeter>();
        services.AddHostedService<PostProcessingWorker>();
    }

    private static void AddOrchestration(IServiceCollection services)
    {
        services.AddSingleton<ScanQueue>();
        services.AddSingleton<IScanRunner, ScanPipeline>();
        services.AddSingleton<ScanLibraries>();
        services.AddSingleton<RefreshReporter>();
        services.AddSingleton<SubtreeEnricher>();
        services.AddSingleton<SubtreePreloader>();
        services.AddSingleton<SubtreeWriter>();
        services.AddSingleton<NewNameRefresher>();
        services.AddSingleton<FileSource>();
        services.AddSingleton<FileWalker>();
        services.AddSingleton<PathScopes>();
        services.AddSingleton<OutdatedFolders>();
        services.AddSingleton<MisplacedFiles>();
        services.AddSingleton<StoredItemSource>();
        services.AddSingleton<StoredItemReader>();
        services.AddHostedService<ScanQueueHost>();

        // The library monitor reports changes to the scanner, and the scanner needs the library monitor.
        services.AddTransient(provider => new Lazy<ILibraryScanner>(provider.GetRequiredService<ILibraryScanner>));

        // The provider manager refreshes items, and that needs the provider manager.
        services.AddTransient(provider => new Lazy<IItemRefresher>(provider.GetRequiredService<IItemRefresher>));
    }

    private static List<Type> GetConcreteTypes(Assembly assembly)
        => assembly.GetTypes().Where(IsConcrete).ToList();

    private static bool IsConcrete(Type type)
        => type.IsClass && !type.IsAbstract && !type.IsGenericTypeDefinition && !type.IsDefined(typeof(CompilerGeneratedAttribute), false);
}
