using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Jellyfin.Database.Implementations;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Manager;
using MediaBrowser.Providers.MediaInfo;
using MediaBrowser.Providers.Plugins.Tmdb.TV;
using MediaBrowser.Providers.Trickplay;

namespace Jellyfin.Scanner.Tests.Architecture;

/// <content>
/// What each folder of the scanner may use of the server.
/// </content>
internal static partial class ScannerArchitectureRules
{
    // A service only belongs in a list if the folder needs it for its own work:
    // - Stages 1 to 3 cannot have one that writes to the database or starts a scan.
    // - Only Stage 3 asks metadata and image providers.
    // - Only Stage 4 reads and writes the repositories.
    // Stage 5 has no list. Its handlers do all kinds of slow work, and each of them stores its own results.
    private static readonly Dictionary<string, HashSet<Type>> _allowedServices = new()
    {
        ["Configuration"] =
        [
            typeof(IConfigurationFactory),
            typeof(IConfigurationManager)
        ],
        ["Interception"] =
        [
            typeof(IHasOrder),
            typeof(IScanInterceptor)
        ],
        ["Threading"] = [],
        ["Identity"] =
        [
            typeof(IDirectoryService),
            typeof(IFileSystem),
            typeof(IHasOrder),
            typeof(IItemIdentityProvider),
            typeof(ILibraryManager)
        ],

        // Without the library manager, Stages 1 and 2 cannot ask the database what a file is.
        ["FileScan"] =
        [
            typeof(IFileScanProvider),
            typeof(IFileSystem),
            typeof(IImageProcessor),
            typeof(IResolverIgnoreRule),
            typeof(IScanIgnoreRule),
            typeof(IServerApplicationPaths)
        ],
        ["Identification"] =
        [
            typeof(IDirectoryService),
            typeof(IFileClassificationProvider),
            typeof(IHasOrder),
            typeof(IImageProcessor)
        ],
        ["Aggregation"] =
        [
            typeof(ICollectionFolder),
            typeof(IContainerResolver),
            typeof(IDirectoryService),
            typeof(ILibraryManager),
            typeof(ILocalizationManager),
            typeof(IServerConfigurationManager)
        ],
        ["Enrichment"] =
        [
            typeof(IApplicationPaths),
            typeof(ICustomMetadataProvider),
            typeof(ICustomMetadataProvider<>),
            typeof(IDirectoryService),
            typeof(IDynamicImageProvider),
            typeof(IEnrichmentInterceptor),
            typeof(IFileSystem),
            typeof(IForcedProvider),
            typeof(IHasArtist),
            typeof(IHasItemChangeMonitor),
            typeof(IHasLookupInfo<>),
            typeof(IHasOrder),
            typeof(IImageProvider),
            typeof(ILibraryManager),
            typeof(ILocalImageProvider),
            typeof(IMetadataEnricher),
            typeof(IMetadataProvider),
            typeof(IMetadataProvider<>),
            typeof(IPreRefreshProvider),
            typeof(IProbeResultSink),
            typeof(IProviderManager),
            typeof(IRemoteImageProvider),
            typeof(IRemoteMetadataProvider),
            typeof(IRemoteMetadataProvider<,>),
            typeof(IRemoteSearchProvider),
            typeof(IRemoteSearchProvider<>),
            typeof(IServerConfigurationManager),
            typeof(IStreamImageProvider),

            // The parts of Stage 3 that are in another project. They are checked like Stage 3 itself.
            typeof(ItemImageProvider),
            typeof(MetadataMerger<,>),
            typeof(ProbeProvider),

            // These two are only named to leave them out, because they write.
            typeof(TmdbMissingEpisodeProvider),
            typeof(TrickplayProvider)
        ],
        ["Persistence"] =
        [
            typeof(ICollectionFolder),
            typeof(ICollectionManager),
            typeof(IExternalDataManager),
            typeof(IFileSystem),
            typeof(IHasAlbumArtist),
            typeof(IHasArtist),
            typeof(IHasOrder),
            typeof(IHasSeries),
            typeof(IImageEncoder),
            typeof(IItemRepository),
            typeof(IItemTypeLookup),
            typeof(ILibraryManager),
            typeof(IPeopleRepository),
            typeof(IPersistenceExecutor),
            typeof(IPersistenceInterceptor),
            typeof(IPersistencePlanner),
            typeof(IPostProcessingQueue),
            typeof(IScanAggregator),
            typeof(IServerApplicationPaths),
            typeof(IServerConfigurationManager)
        ],
        ["Orchestration"] =
        [
            typeof(IAggregationInterceptor),
            typeof(IDirectoryService),
            typeof(IFileChangeQueue),
            typeof(IFileScanInterceptor),
            typeof(IFileScanProvider),
            typeof(IFileSystem),
            typeof(IIdentificationInterceptor),
            typeof(IItemRefresher),
            typeof(IJellyfinDatabaseProvider),
            typeof(ILibraryManager),
            typeof(ILibraryMonitor),
            typeof(ILibraryScanner),
            typeof(IProviderManager),
            typeof(IServerConfigurationManager)
        ]
    };

    // These two managers can do nearly everything, and the names of some methods do not tell that they create items. That is why
    // every member has to be in the list of the folder that uses it.
    private static readonly Dictionary<string, HashSet<string>> _allowedManagerMembers = new()
    {
        ["Identity"] =
        [
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetArtistId),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetGenreId),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetMusicGenreId),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetNewItemId),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetPersonId),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetStudioId)
        ],
        ["Aggregation"] =
        [
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetItemIds),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetItemList)
        ],
        ["Enrichment"] =
        [
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.FindByPath),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetItemList),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetPeople),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.RegisterItem),
            nameof(IProviderManager) + "." + nameof(IProviderManager.GetImageProviders),
            nameof(IProviderManager) + "." + nameof(IProviderManager.GetMetadataProviders),
            nameof(IProviderManager) + "." + nameof(IProviderManager.GetMetadataSavers)
        ],
        ["Persistence"] =
        [
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetArtists),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetItemById),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetItemIds),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetItemList),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetLibraryOptions),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetPeople),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetPeopleNames),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetUserRootFolder),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetVirtualFolders),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.RegisterItem),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.ReportItemAdded),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.ReportItemRemoved),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.ReportItemUpdated),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.RunMetadataSavers),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.UnregisterItem),
            nameof(ILibraryManager) + ".get_" + nameof(ILibraryManager.RootFolder)
        ],
        ["Orchestration"] =
        [
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetCollectionFolders),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetItemById),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetItemIds),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetLibraryOptions),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.GetUserRootFolder),
            nameof(ILibraryManager) + "." + nameof(ILibraryManager.ValidateTopLibraryFolders),
            nameof(IProviderManager) + "." + nameof(IProviderManager.OnRefreshComplete),
            nameof(IProviderManager) + "." + nameof(IProviderManager.OnRefreshProgress),
            nameof(IProviderManager) + "." + nameof(IProviderManager.OnRefreshStart)
        ]
    };

    /// <summary>
    /// Creates the rules that limit every folder to the services in its list.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>A rule for every folder but Stage 5.</returns>
    public static IReadOnlyList<ArchitectureRule> Services(string rootNamespace)
        => FolderOrder.Except(["PostProcessing"]).Select(folder =>
        {
            var services = _allowedServices[folder];
            var members = _allowedManagerMembers.GetValueOrDefault(folder) ?? [];
            return new ArchitectureRule(
                folder + " only uses the services in its list",
                [rootNamespace + "." + folder],
                target => target is Type type
                    ? IsService(type) && !services.Contains(type.IsGenericType ? type.GetGenericTypeDefinition() : type)
                    : target is MethodBase { DeclaringType: { } manager } method
                        && (manager == typeof(ILibraryManager) || manager == typeof(IProviderManager))
                        && !members.Contains(manager.Name + "." + method.Name));
        }).ToList();

    // An interface of the server, or a class that gets one. The class does not count if it only reads files with it, such as a
    // ScanContext or the options of a refresh.
    private static bool IsService(Type type)
        => type.IsInterface
            ? IsPartOfTheServer(type)
            : type.IsClass
                && IsPartOfTheServer(type)
                && !type.IsAssignableTo(typeof(BaseItem))
                && type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .SelectMany(c => c.GetParameters())
                    .Any(p => p.ParameterType.IsInterface && IsPartOfTheServer(p.ParameterType) && p.ParameterType != typeof(IDirectoryService) && p.ParameterType != typeof(IFileSystem));

    private static bool IsPartOfTheServer(Type type)
        => type.Namespace is { } name
            && !name.StartsWith("Jellyfin.Scanner", StringComparison.Ordinal)
            && (name.StartsWith("MediaBrowser.", StringComparison.Ordinal)
                || name.StartsWith("Jellyfin.", StringComparison.Ordinal)
                || name.StartsWith("Emby.", StringComparison.Ordinal)
                || name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));
}
