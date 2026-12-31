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
using Jellyfin.Scanner.Enrichment.Other;
using Jellyfin.Scanner.Enrichment.People;
using Jellyfin.Scanner.Enrichment.Probe;
using Jellyfin.Scanner.FileScan;
using Jellyfin.Scanner.FileScan.Delta;
using Jellyfin.Scanner.FileScan.Ignore;
using Jellyfin.Scanner.FileScan.Subtitles;
using Jellyfin.Scanner.Identification;
using Jellyfin.Scanner.Identification.Book;
using Jellyfin.Scanner.Identification.Extras;
using Jellyfin.Scanner.Identification.Folders;
using Jellyfin.Scanner.Identification.Music;
using Jellyfin.Scanner.Identification.Photo;
using Jellyfin.Scanner.Identification.Sidecars;
using Jellyfin.Scanner.Identification.Tags;
using Jellyfin.Scanner.Identification.Tv;
using Jellyfin.Scanner.Identification.Video;
using Jellyfin.Scanner.Identity;
using Jellyfin.Scanner.Interception;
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
    /// <remarks>
    /// The server has to pass the types that implement them to <see cref="AddScanner"/>, so a new one has to be added there too.
    /// </remarks>
    public static IReadOnlyList<Type> ExtensionPoints { get; } =
    [
        // Stage 1: file scan.
        typeof(IScanIgnoreRule),
        typeof(IFileScanProvider),
        typeof(IFileScanInterceptor),

        // Stage 2: identification.
        typeof(IFileClassificationProvider),
        typeof(IIdentificationInterceptor),

        // Stage 2.5: aggregation.
        typeof(IContainerResolver),
        typeof(IAggregationInterceptor),

        // Stage 3: enrichment.
        typeof(IMetadataEnricher),
        typeof(IEnrichmentInterceptor),

        // Stage 4: persistence.
        typeof(IScanAggregator),
        typeof(IPersistenceInterceptor),

        // Stages 2.5 and 4: what identifies an item.
        typeof(IItemIdentityProvider),

        // Stage 5: post-processing.
        typeof(IPostProcessingJobHandler),
        typeof(IPostProcessingInterceptor)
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
        typeof(IKnownItemIndex),
        typeof(IItemIdentityService),
        typeof(IItemIdGenerator),
        typeof(IFileComparer)
    ];

    /// <summary>
    /// Adds the scanner services.
    /// </summary>
    /// <remarks>
    /// A plugin extends a stage with a public class that implements one of the interfaces named at that stage below. The server
    /// finds the class, so the plugin does not register it itself. There are two kinds of interfaces: some do a part of the work
    /// of a stage, and the interceptors see and change what the stage has produced.
    /// </remarks>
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

        // Calls the interceptors of any stage, in the order of their Order.
        services.AddSingleton(typeof(InterceptorChain<>));

        // Stage 1: file scan. Plugins can implement
        // - IScanIgnoreRule: keeps files and folders out of the library. One rule is enough to exclude something.
        // - IFileScanProvider: finds files. All providers run.
        // - IFileScanInterceptor: sees each file after it was compared with the database. Can leave it out of the scan, or have
        //   an unchanged file scanned again.
        AddFileScan(services);

        // Stage 2: identification. Plugins can implement
        // - IFileClassificationProvider: says what a file is, such as a movie or an episode.
        // - IIdentificationInterceptor: sees what a file was identified as. Can correct it, or leave the file out of the scan.
        AddIdentification(services);

        // Stage 2.5: aggregation. Plugins can implement
        // - IContainerResolver: describes a kind of container, such as a series or an album. Replaces the built-in one.
        // - IAggregationInterceptor: sees each new or changed item and container before it gets its metadata.
        AddAggregation(services);

        // Stage 3: enrichment. Plugins can implement
        // - IMetadataEnricher: gets the metadata of the items it handles. Replaces the built-in one for them.
        // - IEnrichmentInterceptor: sees each item with all its metadata, images and streams. Can change them.
        // - The metadata, image and NFO providers outside the scanner, such as IRemoteMetadataProvider. The built-in enrichers
        //   call them, so they are the usual way to add a source of metadata.
        AddEnrichment(services);

        // Stage 4: persistence. Plugins can implement
        // - IScanAggregator: adds changes that follow from others to a plan, and runs once at the end of each scan.
        // - IPersistenceInterceptor: sees each plan right before it is written, and the result after it was committed. Can
        //   change the plan.
        AddPersistence(services);

        // Stages 2.5 and 4 also find out whether something that looks new is stored already. Plugins can implement
        // - IItemIdentityProvider: says what identifies an item. Is asked together with the built-in ones.

        // Stage 5: post-processing. Plugins can implement
        // - IPostProcessingJobHandler: does slow work on single items. Replaces the built-in one for the same type of job.
        // - IPostProcessingInterceptor: sees each job before and after it runs. Can skip it.
        AddPostProcessing(services);

        // Connects the stages. Plugins cannot replace this, but can use ILibraryScanner to start scans, to list the active ones,
        // and to listen to their progress and their end. An extension has to ask for a Lazy<ILibraryScanner>, because the scanner
        // creates the extensions.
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

    private static void AddFileScan(IServiceCollection services)
    {
        services.AddSingleton<ScanIgnoreRuleSet>();
        services.AddSingleton<ChangeDetector>();
        services.AddSingleton<OutdatedFolders>();
        services.AddSingleton<MultiFileSubtitles>();
        services.AddSingleton<ExternalFileExtensions>();
        services.AddSingleton<IMultiFileSubtitle, VobSub>();
    }

    private static void AddIdentification(IServiceCollection services)
    {
        services.AddSingleton<ClassificationRunner>();
        services.AddSingleton<FolderReader>();
        services.AddSingleton<FolderChainReader>();
        services.AddSingleton<VideoFolderReader>();
        services.AddSingleton<VideoTypeReader>();
        services.AddSingleton<BookFolderReader>();
        services.AddSingleton<EpisodeNameParser>();
        services.AddSingleton<TvContainers>();
        services.AddSingleton<PhotoRules>();
        services.AddSingleton<SidecarHintReader>();
        services.AddSingleton<AudioTagReader>();

        services.AddSingleton<TvFolderRule>();
        services.AddSingleton<IFolderRule>(p => p.GetRequiredService<TvFolderRule>());
        services.AddSingleton<IFolderRule, MusicFolderRule>();
        services.AddSingleton<IFolderRule, PhotoFolderRule>();
        services.AddSingleton<IFolderRule, BookFolderRule>();
        services.AddSingleton<IFolderRule, VideoFolderRule>();
        services.AddSingleton<IFolderRule, BoxSetFolderRule>();
        services.AddSingleton<ExtrasFolders>();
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
        services.AddSingleton<MisplacedItems>();
        services.AddSingleton<ChangedFolders>();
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
        services.AddSingleton<PostponedListEnricher>();
        services.AddSingleton<AmbiguityResolver>();

        // In the order they run.
        services.AddSingleton<IAmbiguityCheck, NameCheck>();
        services.AddSingleton<IAmbiguityCheck, FolderCheck>();
        services.AddSingleton<IAmbiguityCheck, OnlineCheck>();
    }

    private static void AddPersistence(IServiceCollection services)
    {
        services.AddSingleton<PersistenceRunner>();
        services.AddSingleton<SubtreePersister>();
        services.AddSingleton<PlanWriter>();
        services.AddSingleton<StoredItems>();
        services.AddSingleton<StoredItemPreloader>();
        services.AddSingleton<MoveMatcher>();
        services.AddSingleton<MoveCandidateFinder>();
        services.AddSingleton<MovedItemUpdater>();
        services.AddSingleton<ContainerMatcher>();
        services.AddSingleton<ReferenceUpdater>();
        services.AddSingleton<VersionPlanner>();
        services.AddSingleton<DeletionPlanner>();
        services.AddSingleton<NewestMediaUpdater>();
        services.AddSingleton<ItemFileCleaner>();
        services.AddSingleton<VersionImages>();
        services.AddSingleton<UserDataHeirFinder>();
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
        services.AddSingleton<EnrichmentLimiter>();
        services.AddSingleton<SubtreeEnricher>();
        services.AddSingleton<SubtreeWriter>();
        services.AddSingleton<UnreadLists>();
        services.AddSingleton<OutdatedItems>();
        services.AddSingleton<NewNameRefresher>();
        services.AddSingleton<FileSource>();
        services.AddSingleton<FileWalker>();
        services.AddSingleton<PathScopes>();
        services.AddSingleton<NeighbourWalker>();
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
