#pragma warning disable CS1591
#pragma warning disable CA5394

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BitFaster.Caching.Lru;
using Emby.Naming.Common;
using Emby.Naming.TV;
using Emby.Naming.Video;
using Emby.Server.Implementations.Library.Resolvers;
using Emby.Server.Implementations.Playlists;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using Emby.Server.Implementations.Sorting;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Controller.Sorting;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Library;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;
using Episode = MediaBrowser.Controller.Entities.TV.Episode;
using EpisodeInfo = Emby.Naming.TV.EpisodeInfo;
using Genre = MediaBrowser.Controller.Entities.Genre;
using Person = MediaBrowser.Controller.Entities.Person;
using VideoResolver = Emby.Naming.Video.VideoResolver;

namespace Emby.Server.Implementations.Library
{
    /// <summary>
    /// Class LibraryManager.
    /// </summary>
    public class LibraryManager : ILibraryManager
    {
        private const string ShortcutFileExtension = ".mblink";

        private readonly ILogger<LibraryManager> _logger;
        private readonly ITaskManager _taskManager;
        private readonly IUserManager _userManager;
        private readonly IUserDataManager _userDataManager;
        private readonly IServerConfigurationManager _configurationManager;
        private readonly Lazy<ILibraryMonitor> _libraryMonitorFactory;
        private readonly Lazy<IProviderManager> _providerManagerFactory;
        private readonly Lazy<IUserViewManager> _userViewManagerFactory;
        private readonly IServerApplicationHost _appHost;
        private readonly IFileSystem _fileSystem;
        private readonly IItemRepository _itemRepository;
        private readonly IItemPersistenceService _persistenceService;
        private readonly INextUpService _nextUpService;
        private readonly IItemCountService _countService;
        private readonly ILinkedChildrenService _linkedChildrenService;
        private readonly IImageProcessor _imageProcessor;
        private readonly NamingOptions _namingOptions;
        private readonly IPeopleRepository _peopleRepository;
        private readonly ExtraResolver _extraResolver;
        private readonly IPathManager _pathManager;
        private readonly ILocalizationManager _localization;
        private readonly IDirectoryService _directoryService;
        private readonly FastConcurrentLru<Guid, BaseItem> _cache;

        // The by-name item each clean name resolves to. A scan asks for the same handful of genres and
        // studios on every chunk it saves, and each miss is a query.
        private readonly ConcurrentDictionary<(BaseItemKind Kind, string CleanName), Guid> _byNameCache = new();

        // Held while a by-name item is created, because its id comes from its path rather than being
        // generated: two scan threads reaching the same new genre would otherwise both insert it.
        private readonly object _byNameCreationLock = new();

        private readonly DotIgnoreIgnoreRule _dotIgnoreIgnoreRule;
        private readonly IMediaStreamRepository _mediaStreamRepository;
        private readonly Lazy<IExternalDataManager> _externalDataManagerFactory;

        /// <summary>
        /// The _root folder sync lock.
        /// </summary>
        private readonly Lock _rootFolderSyncLock = new();
        private readonly Lock _userRootFolderSyncLock = new();

        private readonly TimeSpan _viewRefreshInterval = TimeSpan.FromHours(24);

        /// <summary>
        /// The _root folder.
        /// </summary>
        private volatile AggregateFolder? _rootFolder;
        private volatile UserRootFolder? _userRootFolder;

        private bool _wizardCompleted;

        /// <summary>
        /// Initializes a new instance of the <see cref="LibraryManager" /> class.
        /// </summary>
        /// <param name="appHost">The application host.</param>
        /// <param name="loggerFactory">The logger factory.</param>
        /// <param name="taskManager">The task manager.</param>
        /// <param name="userManager">The user manager.</param>
        /// <param name="configurationManager">The configuration manager.</param>
        /// <param name="userDataManager">The user data manager.</param>
        /// <param name="libraryMonitorFactory">The library monitor.</param>
        /// <param name="fileSystem">The file system.</param>
        /// <param name="providerManagerFactory">The provider manager.</param>
        /// <param name="userViewManagerFactory">The user view manager.</param>
        /// <param name="itemRepository">The item repository.</param>
        /// <param name="persistenceService">The item persistence service.</param>
        /// <param name="nextUpService">The next up service.</param>
        /// <param name="countService">The item count service.</param>
        /// <param name="linkedChildrenService">The linked children service.</param>
        /// <param name="imageProcessor">The image processor.</param>
        /// <param name="namingOptions">The naming options.</param>
        /// <param name="directoryService">The directory service.</param>
        /// <param name="peopleRepository">The people repository.</param>
        /// <param name="pathManager">The path manager.</param>
        /// <param name="dotIgnoreIgnoreRule">The .ignore rule handler.</param>
        /// <param name="localization">The localization manager.</param>
        /// <param name="mediaStreamRepository">The media stream repository.</param>
        /// <param name="externalDataManagerFactory">The external data manager (lazy, to break the DI cycle through ChapterManager).</param>
        public LibraryManager(
            IServerApplicationHost appHost,
            ILoggerFactory loggerFactory,
            ITaskManager taskManager,
            IUserManager userManager,
            IServerConfigurationManager configurationManager,
            IUserDataManager userDataManager,
            Lazy<ILibraryMonitor> libraryMonitorFactory,
            IFileSystem fileSystem,
            Lazy<IProviderManager> providerManagerFactory,
            Lazy<IUserViewManager> userViewManagerFactory,
            IItemRepository itemRepository,
            IItemPersistenceService persistenceService,
            INextUpService nextUpService,
            IItemCountService countService,
            ILinkedChildrenService linkedChildrenService,
            IImageProcessor imageProcessor,
            NamingOptions namingOptions,
            IDirectoryService directoryService,
            IPeopleRepository peopleRepository,
            IPathManager pathManager,
            DotIgnoreIgnoreRule dotIgnoreIgnoreRule,
            ILocalizationManager localization,
            IMediaStreamRepository mediaStreamRepository,
            Lazy<IExternalDataManager> externalDataManagerFactory)
        {
            _appHost = appHost;
            _logger = loggerFactory.CreateLogger<LibraryManager>();
            _taskManager = taskManager;
            _userManager = userManager;
            _configurationManager = configurationManager;
            _userDataManager = userDataManager;
            _libraryMonitorFactory = libraryMonitorFactory;
            _fileSystem = fileSystem;
            _providerManagerFactory = providerManagerFactory;
            _userViewManagerFactory = userViewManagerFactory;
            _itemRepository = itemRepository;
            _persistenceService = persistenceService;
            _nextUpService = nextUpService;
            _countService = countService;
            _linkedChildrenService = linkedChildrenService;
            _imageProcessor = imageProcessor;

            _cache = new FastConcurrentLru<Guid, BaseItem>(_configurationManager.Configuration.CacheSize);

            _namingOptions = namingOptions;
            _peopleRepository = peopleRepository;
            _pathManager = pathManager;
            _dotIgnoreIgnoreRule = dotIgnoreIgnoreRule;
            _dotIgnoreIgnoreRule.SetLibraryRootsProvider(GetLibraryRootPaths);
            _localization = localization;
            _directoryService = directoryService;
            _extraResolver = new ExtraResolver(loggerFactory.CreateLogger<ExtraResolver>(), namingOptions, directoryService);

            _configurationManager.ConfigurationUpdated += ConfigurationUpdated;

            _mediaStreamRepository = mediaStreamRepository;
            _externalDataManagerFactory = externalDataManagerFactory;

            RecordConfigurationValues(_configurationManager.Configuration);
        }

        /// <summary>
        /// Occurs when [item added].
        /// </summary>
        public event EventHandler<ItemChangeEventArgs>? ItemAdded;

        /// <summary>
        /// Occurs when [item updated].
        /// </summary>
        public event EventHandler<ItemChangeEventArgs>? ItemUpdated;

        /// <summary>
        /// Occurs when [item removed].
        /// </summary>
        public event EventHandler<ItemChangeEventArgs>? ItemRemoved;

        /// <summary>
        /// Gets the root folder.
        /// </summary>
        /// <value>The root folder.</value>
        public AggregateFolder RootFolder
        {
            get
            {
                if (_rootFolder is null)
                {
                    lock (_rootFolderSyncLock)
                    {
                        _rootFolder ??= CreateRootFolder();
                    }
                }

                return _rootFolder;
            }
        }

        private ILibraryMonitor LibraryMonitor => _libraryMonitorFactory.Value;

        private IProviderManager ProviderManager => _providerManagerFactory.Value;

        private IUserViewManager UserViewManager => _userViewManagerFactory.Value;

        /// <summary>
        /// Gets or sets the postscan tasks.
        /// </summary>
        /// <value>The postscan tasks.</value>
        private ILibraryPostScanTask[] PostScanTasks { get; set; } = [];

        /// <summary>
        /// Gets or sets the intro providers.
        /// </summary>
        /// <value>The intro providers.</value>
        private IIntroProvider[] IntroProviders { get; set; } = [];

        /// <summary>
        /// Gets or sets the list of entity resolution ignore rules.
        /// </summary>
        /// <value>The entity resolution ignore rules.</value>
        private IResolverIgnoreRule[] EntityResolutionIgnoreRules { get; set; } = [];

        /// <summary>
        /// Gets or sets the list of currently registered entity resolvers.
        /// </summary>
        /// <value>The entity resolvers enumerable.</value>
        private IItemResolver[] EntityResolvers { get; set; } = [];

        private IMultiItemResolver[] MultiItemResolvers { get; set; } = [];

        /// <summary>
        /// Gets or sets the comparers.
        /// </summary>
        /// <value>The comparers.</value>
        private IBaseItemComparer[] Comparers { get; set; } = [];

        public bool IsScanRunning { get; private set; }

        /// <summary>
        /// Adds the parts.
        /// </summary>
        /// <param name="rules">The rules.</param>
        /// <param name="resolvers">The resolvers.</param>
        /// <param name="introProviders">The intro providers.</param>
        /// <param name="itemComparers">The item comparers.</param>
        /// <param name="postScanTasks">The post scan tasks.</param>
        public void AddParts(
            IEnumerable<IResolverIgnoreRule> rules,
            IEnumerable<IItemResolver> resolvers,
            IEnumerable<IIntroProvider> introProviders,
            IEnumerable<IBaseItemComparer> itemComparers,
            IEnumerable<ILibraryPostScanTask> postScanTasks)
        {
            EntityResolutionIgnoreRules = rules.ToArray();
            EntityResolvers = resolvers.OrderBy(i => i.Priority).ToArray();
            MultiItemResolvers = EntityResolvers.OfType<IMultiItemResolver>().ToArray();
            IntroProviders = introProviders.ToArray();
            Comparers = itemComparers.ToArray();
            PostScanTasks = postScanTasks.ToArray();
        }

        /// <summary>
        /// Records the configuration values.
        /// </summary>
        /// <param name="configuration">The configuration.</param>
        private void RecordConfigurationValues(ServerConfiguration configuration)
        {
            _wizardCompleted = configuration.IsStartupWizardCompleted;
        }

        /// <summary>
        /// Configurations the updated.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="EventArgs" /> instance containing the event data.</param>
        private void ConfigurationUpdated(object? sender, EventArgs e)
        {
            var config = _configurationManager.Configuration;

            var wizardChanged = config.IsStartupWizardCompleted != _wizardCompleted;

            RecordConfigurationValues(config);

            if (wizardChanged)
            {
                QueueLibraryScan();
            }
        }

        public void RegisterItem(BaseItem item)
        {
            ArgumentNullException.ThrowIfNull(item);

            if (item is IItemByName)
            {
                if (item is not MusicArtist)
                {
                    return;
                }
            }
            else if (!item.IsFolder)
            {
                if (item is not Video && item is not LiveTvChannel)
                {
                    return;
                }
            }

            _cache.AddOrUpdate(item.Id, item);
        }

        public void DeleteItem(BaseItem item, DeleteOptions options)
        {
            DeleteItem(item, options, false);
        }

        public void DeleteItem(BaseItem item, DeleteOptions options, bool notifyParentItem)
        {
            ArgumentNullException.ThrowIfNull(item);

            var parent = item.GetOwner() ?? item.GetParent();

            DeleteItem(item, options, parent, notifyParentItem);
        }

        public void DeleteItemsUnsafeFast(IReadOnlyCollection<BaseItem> items, bool deleteSourceFiles = false)
        {
            if (items.Count == 0)
            {
                return;
            }

            var pathMaps = items.Select(e =>
                (Item: e,
                InternalPath: GetInternalMetadataPaths(e),
                DeletePaths: deleteSourceFiles ? e.GetDeletePaths() : [])).ToArray();

            foreach (var (item, internalPaths, pathsToDelete) in pathMaps)
            {
                foreach (var metadataPath in internalPaths)
                {
                    if (!Directory.Exists(metadataPath))
                    {
                        continue;
                    }

                    _logger.LogDebug(
                        "Deleting metadata path, Type: {Type}, Name: {Name}, Path: {Path}, Id: {Id}",
                        item.GetType().Name,
                        item.Name ?? "Unknown name",
                        metadataPath,
                        item.Id);

                    try
                    {
                        Directory.Delete(metadataPath, true);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error deleting {MetadataPath}", metadataPath);
                    }
                }

                foreach (var fileSystemInfo in pathsToDelete)
                {
                    DeleteItemPath(item, false, fileSystemInfo);
                }
            }

            var externalDataManager = _externalDataManagerFactory.Value;
            foreach (var (item, _, _) in pathMaps)
            {
                externalDataManager.DeleteExternalItemFiles(item);
            }

            _persistenceService.DeleteItem([.. pathMaps.Select(f => f.Item.Id)]);

            InvalidateByNameCache(pathMaps.Select(f => f.Item));

            // Evict the deleted items from the cache and announce each removal.
            foreach (var (item, _, _) in pathMaps)
            {
                _cache.TryRemove(item.Id, out _);
                ReportItemRemoved(item, item.GetOwner() ?? item.GetParent());
            }
        }

        public void DeleteItem(BaseItem item, DeleteOptions options, BaseItem parent, bool notifyParentItem)
        {
            ArgumentNullException.ThrowIfNull(item);

            if (item.SourceType == SourceType.Channel)
            {
                if (options.DeleteFromExternalProvider)
                {
                    try
                    {
                        BaseItem.ChannelManager.DeleteItem(item).GetAwaiter().GetResult();
                    }
                    catch (ArgumentException)
                    {
                        // channel no longer installed
                    }
                }

                options.DeleteFileLocation = false;
            }

            if (item is LiveTvProgram)
            {
                _logger.LogDebug(
                    "Removing item, Type: {Type}, Name: {Name}, Path: {Path}, Id: {Id}",
                    item.GetType().Name,
                    item.Name ?? "Unknown name",
                    item.Path ?? string.Empty,
                    item.Id);
            }
            else
            {
                _logger.LogInformation(
                    "Removing item, Type: {Type}, Name: {Name}, Path: {Path}, Id: {Id}",
                    item.GetType().Name,
                    item.Name ?? "Unknown name",
                    item.Path ?? string.Empty,
                    item.Id);
            }

            // If deleting a primary version video, clear PrimaryVersionId from alternate versions
            // OwnerId check: items with OwnerId set are alternate versions or extras, not primaries
            if (item is Video video && !video.PrimaryVersionId.HasValue && video.OwnerId.IsEmpty())
            {
                var localAlternateIds = GetLocalAlternateVersionIds(video).ToHashSet();
                var allAlternateVersions = localAlternateIds
                    .Concat(GetLinkedAlternateVersions(video).Select(v => v.Id))
                    .Distinct()
                    .Select(id => GetItemById(id))
                    .OfType<Video>();

                // Partition alternates by whether their files still exist on disk
                var alternateVersions = new List<Video>();
                var missingAlternates = new List<Video>();
                foreach (var alt in allAlternateVersions)
                {
                    if (!string.IsNullOrEmpty(alt.Path) && !_fileSystem.FileExists(alt.Path))
                    {
                        missingAlternates.Add(alt);
                    }
                    else
                    {
                        alternateVersions.Add(alt);
                    }
                }

                // Delete alternates whose files no longer exist to avoid ghost items.
                // Clear PrimaryVersionId first so DeleteItem doesn't try to update the primary being deleted.
                foreach (var missing in missingAlternates)
                {
                    _logger.LogInformation(
                        "Deleting missing alternate version {Name} ({Path})",
                        missing.Name ?? "Unknown name",
                        missing.Path ?? string.Empty);
                    missing.SetPrimaryVersionId(null);
                    missing.OwnerId = Guid.Empty;
                    missing.LocalAlternateVersions = [];
                    missing.LinkedAlternateVersions = [];
                    DeleteItem(missing, new DeleteOptions { DeleteFileLocation = false }, false);
                }

                if (alternateVersions.Count > 0)
                {
                    _logger.LogInformation(
                        "Clearing PrimaryVersionId from {Count} alternate versions of {Name}",
                        alternateVersions.Count,
                        item.Name ?? "Unknown name");

                    // Promote the first alternate version to be the new primary
                    var newPrimary = alternateVersions[0];
                    newPrimary.SetPrimaryVersionId(null);
                    newPrimary.OwnerId = Guid.Empty;

                    // Transfer alternate version arrays from old primary to new primary
                    // so UpdateToRepositoryAsync creates correct LinkedChildren entries
                    newPrimary.LocalAlternateVersions = video.LocalAlternateVersions
                        .Where(p => !string.Equals(p, newPrimary.Path, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    newPrimary.LinkedAlternateVersions = video.LinkedAlternateVersions
                        .Where(lc => !lc.ItemId.HasValue || !lc.ItemId.Value.Equals(newPrimary.Id))
                        .ToArray();

                    newPrimary.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).GetAwaiter().GetResult();

                    // Re-route playlist/collection references from deleted primary to new primary
                    RerouteLinkedChildReferencesAsync(video.Id, newPrimary.Id).GetAwaiter().GetResult();

                    // Update remaining alternates to point to new primary
                    foreach (var alternate in alternateVersions.Skip(1))
                    {
                        alternate.SetPrimaryVersionId(newPrimary.Id);
                        // Only set OwnerId for local alternates; linked alternates are independent items
                        alternate.OwnerId = localAlternateIds.Contains(alternate.Id) ? newPrimary.Id : Guid.Empty;
                        alternate.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).GetAwaiter().GetResult();
                    }
                }
            }
            else if (item is Video alternateVideo && alternateVideo.PrimaryVersionId.HasValue)
            {
                // If deleting an alternate version, re-route references to its primary
                RerouteLinkedChildReferencesAsync(alternateVideo.Id, alternateVideo.PrimaryVersionId.Value).GetAwaiter().GetResult();

                // Remove deleted alternate from primary's LinkedAlternateVersions
                if (GetItemById(alternateVideo.PrimaryVersionId.Value) is Video primaryVideo)
                {
                    primaryVideo.LinkedAlternateVersions = primaryVideo.LinkedAlternateVersions
                        .Where(lc => !lc.ItemId.HasValue || !lc.ItemId.Value.Equals(alternateVideo.Id))
                        .ToArray();
                    primaryVideo.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).GetAwaiter().GetResult();
                }
            }

            var children = item.IsFolder
                ? ((Folder)item).GetRecursiveChildren(false)
                : [];

            foreach (var metadataPath in GetMetadataPaths(item, children))
            {
                if (!Directory.Exists(metadataPath))
                {
                    continue;
                }

                _logger.LogDebug(
                    "Deleting metadata path, Type: {Type}, Name: {Name}, Path: {Path}, Id: {Id}",
                    item.GetType().Name,
                    item.Name ?? "Unknown name",
                    metadataPath,
                    item.Id);

                try
                {
                    Directory.Delete(metadataPath, true);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error deleting {MetadataPath}", metadataPath);
                }
            }

            if ((options.DeleteFileLocation && item.IsFileProtocol) || IsInternalItem(item))
            {
                // Assume only the first is required
                // Add this flag to GetDeletePaths if required in the future
                var isRequiredForDelete = true;

                foreach (var fileSystemInfo in item.GetDeletePaths())
                {
                    DeleteItemPath(item, isRequiredForDelete, fileSystemInfo);

                    isRequiredForDelete = false;
                }
            }

            item.SetParent(null);

            var externalDataManager = _externalDataManagerFactory.Value;
            externalDataManager.DeleteExternalItemFiles(item);
            foreach (var child in children)
            {
                externalDataManager.DeleteExternalItemFiles(child);
            }

            _persistenceService.DeleteItem([item.Id, .. children.Select(f => f.Id)]);
            InvalidateByNameCache([item, .. children]);
            _cache.TryRemove(item.Id, out _);
            foreach (var child in children)
            {
                _cache.TryRemove(child.Id, out _);
            }

            if (parent is Folder folder)
            {
                folder.Children = null;
                folder.UserData = null;
            }

            // Announce the descendants before the item itself.
            foreach (var child in children)
            {
                ReportItemRemoved(child, item);
            }

            ReportItemRemoved(item, parent);
        }

        private void DeleteItemPath(BaseItem item, bool isRequiredForDelete, FileSystemMetadata fileSystemInfo)
        {
            if (Directory.Exists(fileSystemInfo.FullName) || File.Exists(fileSystemInfo.FullName))
            {
                try
                {
                    _logger.LogInformation(
                        "Deleting item path, Type: {Type}, Name: {Name}, Path: {Path}, Id: {Id}",
                        item.GetType().Name,
                        item.Name ?? "Unknown name",
                        fileSystemInfo.FullName,
                        item.Id);

                    if (fileSystemInfo.IsDirectory)
                    {
                        Directory.Delete(fileSystemInfo.FullName, true);
                    }
                    else
                    {
                        File.Delete(fileSystemInfo.FullName);
                    }
                }
                catch (DirectoryNotFoundException)
                {
                    _logger.LogInformation(
                        "Directory not found, only removing from database, Type: {Type}, Name: {Name}, Path: {Path}, Id: {Id}",
                        item.GetType().Name,
                        item.Name ?? "Unknown name",
                        fileSystemInfo.FullName,
                        item.Id);
                }
                catch (FileNotFoundException)
                {
                    _logger.LogInformation(
                        "File not found, only removing from database, Type: {Type}, Name: {Name}, Path: {Path}, Id: {Id}",
                        item.GetType().Name,
                        item.Name ?? "Unknown name",
                        fileSystemInfo.FullName,
                        item.Id);
                }
                catch (IOException)
                {
                    if (isRequiredForDelete)
                    {
                        throw;
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    if (isRequiredForDelete)
                    {
                        throw;
                    }
                }
            }
        }

        private bool IsInternalItem(BaseItem item)
        {
            if (!item.IsFileProtocol)
            {
                return false;
            }

            var pathToCheck = item switch
            {
                Genre => _configurationManager.ApplicationPaths.GenrePath,
                MusicArtist => _configurationManager.ApplicationPaths.ArtistsPath,
                MusicGenre => _configurationManager.ApplicationPaths.MusicGenrePath,
                Person => _configurationManager.ApplicationPaths.PeoplePath,
                Studio => _configurationManager.ApplicationPaths.StudioPath,
                Year => _configurationManager.ApplicationPaths.YearPath,
                _ => null
            };

            var itemPath = item.Path;
            if (!string.IsNullOrEmpty(pathToCheck) && !string.IsNullOrEmpty(itemPath))
            {
                var cleanPath = _fileSystem.GetValidFilename(itemPath);
                var cleanCheckPath = _fileSystem.GetValidFilename(pathToCheck);

                return cleanPath.StartsWith(cleanCheckPath, StringComparison.Ordinal);
            }

            return false;
        }

        private List<string> GetMetadataPaths(BaseItem item, IEnumerable<BaseItem> children)
        {
            var list = GetInternalMetadataPaths(item);
            foreach (var child in children)
            {
                list.AddRange(GetInternalMetadataPaths(child));
            }

            return list;
        }

        private List<string> GetInternalMetadataPaths(BaseItem item)
        {
            var list = new List<string>
            {
                item.GetInternalMetadataPath()
            };

            if (item is Video video)
            {
                // Trickplay
                list.Add(_pathManager.GetTrickplayDirectory(video));

                // Chapter Images
                list.Add(_pathManager.GetChapterImageFolderPath(video));

                // Subtitles and attachments
                foreach (var mediaSource in item.GetMediaSources())
                {
                    var subtitleFolder = _pathManager.GetSubtitleFolderPath(mediaSource.Id);
                    if (subtitleFolder is not null)
                    {
                        list.Add(subtitleFolder);
                    }

                    var attachmentFolder = _pathManager.GetAttachmentFolderPath(mediaSource.Id);
                    if (attachmentFolder is not null)
                    {
                        list.Add(attachmentFolder);
                    }
                }
            }

            return list;
        }

        /// <summary>
        /// Resolves the item.
        /// </summary>
        /// <param name="args">The args.</param>
        /// <param name="resolvers">The resolvers.</param>
        /// <returns>BaseItem.</returns>
        private BaseItem? ResolveItem(ItemResolveArgs args, IItemResolver[]? resolvers)
        {
            var item = (resolvers ?? EntityResolvers).Select(r => Resolve(args, r))
                .FirstOrDefault(i => i is not null);

            if (item is not null)
            {
                ResolverHelper.SetInitialItemValues(item, args, _fileSystem, this);
            }

            return item;
        }

        private BaseItem? Resolve(ItemResolveArgs args, IItemResolver resolver)
        {
            try
            {
                return resolver.ResolvePath(args);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in {Resolver} resolving {Path}", resolver.GetType().Name, args.Path);
                return null;
            }
        }

        public Guid GetNewItemId(string key, Type type)
        {
            return GetNewItemIdInternal(key, type, false);
        }

        private Guid GetNewItemIdInternal(string key, Type type, bool forceCaseInsensitive)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentNullException.ThrowIfNull(type);

            string programDataPath = _configurationManager.ApplicationPaths.ProgramDataPath;
            if (key.StartsWith(programDataPath, StringComparison.Ordinal))
            {
                // Try to normalize paths located underneath program-data in an attempt to make them more portable
                key = key.Substring(programDataPath.Length)
                    .TrimStart('/', '\\')
                    .Replace('/', '\\');
            }

            if (forceCaseInsensitive || !_configurationManager.Configuration.EnableCaseSensitiveItemIds)
            {
                key = key.ToLowerInvariant();
            }

            key = type.FullName + key;

            return key.GetMD5();
        }

        public BaseItem? ResolvePath(
            FileSystemMetadata fileInfo,
            Folder? parent = null,
            IDirectoryService? directoryService = null,
            CollectionType? collectionType = null)
            => ResolvePath(fileInfo, directoryService ?? new DirectoryService(_fileSystem), null, parent, collectionType);

        private void SetAdditionalPartsFromStack(Video altVideo, string path)
        {
            if (altVideo.AdditionalParts is { Length: > 0 })
            {
                return;
            }

            var directory = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(directory))
            {
                return;
            }

            IEnumerable<FileSystemMetadata> siblings;
            try
            {
                siblings = _fileSystem.GetFiles(directory);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to enumerate siblings to detect stack for {Path}", path);
                return;
            }

            var stacks = StackResolver.Resolve(siblings, _namingOptions);
            foreach (var stack in stacks)
            {
                if (stack.Files.Count > 1
                    && string.Equals(stack.Files[0], path, StringComparison.OrdinalIgnoreCase))
                {
                    altVideo.AdditionalParts = stack.Files.Skip(1).ToArray();
                    return;
                }
            }
        }

        /// <inheritdoc />
        public Video? ResolveAlternateVersion(string path, Type expectedVideoType, Folder? parent, CollectionType? collectionType)
        {
            // Clean up any existing item saved with wrong type (e.g. Video instead of Movie).
            // This happens when items were previously resolved without proper type context
            // in mixed-content libraries where collectionType is null.
            var expectedId = GetNewItemId(path, expectedVideoType);
            if (expectedVideoType != typeof(Video))
            {
                var wrongTypeId = GetNewItemId(path, typeof(Video));
                if (!wrongTypeId.Equals(expectedId) && GetItemById(wrongTypeId) is Video wrongTypeItem)
                {
                    _logger.LogInformation(
                        "Removing alternate version with wrong type {WrongType}, expected {ExpectedType}: {Path}",
                        wrongTypeItem.GetType().Name,
                        expectedVideoType.Name,
                        path);

                    // A full DeleteItem would save the primary version, which resolves its
                    // alternates again and re-enters here before this row is gone.
                    DeleteItemsUnsafeFast([wrongTypeItem]);

                    // The fast path skips the parent bookkeeping, and the stale item is listed
                    // under its ParentId, so that folder's cached listing has to be dropped.
                    if (wrongTypeItem.GetParent() is Folder staleParent)
                    {
                        staleParent.Children = null;
                        staleParent.UserData = null;
                    }
                }
            }

            var resolved = ResolvePath(
                _fileSystem.GetFileSystemInfo(path),
                parent,
                collectionType: collectionType) as Video;

            if (resolved is null)
            {
                return null;
            }

            // Ensure the alternate version has the same concrete type as the primary video.
            // ResolvePath may return a generic Video for files in mixed-content libraries
            // where collectionType is null, even though the primary is a Movie/Episode/etc.
            if (resolved.GetType() != expectedVideoType)
            {
                if (Activator.CreateInstance(expectedVideoType) is Video correctVideo)
                {
                    correctVideo.Path = resolved.Path;
                    correctVideo.Name = resolved.Name;
                    correctVideo.VideoType = resolved.VideoType;
                    correctVideo.ProductionYear = resolved.ProductionYear;
                    correctVideo.ExtraType = resolved.ExtraType;
                    resolved = correctVideo;
                }
            }

            resolved.Id = expectedId;
            return resolved;
        }

        private BaseItem? ResolvePath(
            FileSystemMetadata fileInfo,
            IDirectoryService directoryService,
            IItemResolver[]? resolvers,
            Folder? parent = null,
            CollectionType? collectionType = null,
            LibraryOptions? libraryOptions = null)
        {
            ArgumentNullException.ThrowIfNull(fileInfo);

            var fullPath = fileInfo.FullName;

            if (collectionType is null && parent is not null)
            {
                collectionType = GetContentTypeOverride(fullPath, true);
            }

            var args = new ItemResolveArgs(_configurationManager.ApplicationPaths, this)
            {
                Parent = parent,
                FileInfo = fileInfo,
                CollectionType = collectionType,
                LibraryOptions = libraryOptions
            };

            // Return null if ignore rules deem that we should do so
            if (IgnoreFile(args.FileInfo, args.Parent))
            {
                return null;
            }

            // Gather child folder and files
            if (args.IsDirectory)
            {
                var isPhysicalRoot = args.IsPhysicalRoot;

                // When resolving the root, we need it's grandchildren (children of user views)
                var flattenFolderDepth = isPhysicalRoot ? 2 : 0;

                FileSystemMetadata[] files;
                var isVf = args.IsVf;

                try
                {
                    files = FileData.GetFilteredFileSystemEntries(directoryService, args.Path, _fileSystem, _appHost, _logger, args, flattenFolderDepth: flattenFolderDepth, resolveShortcuts: isPhysicalRoot || isVf);
                }
                catch (Exception ex)
                {
                    if (parent is not null && parent.IsPhysicalRoot)
                    {
                        _logger.LogError(ex, "Error in GetFilteredFileSystemEntries isPhysicalRoot: {0} IsVf: {1}", isPhysicalRoot, isVf);

                        files = [];
                    }
                    else
                    {
                        throw;
                    }
                }

                // Need to remove sub-paths that may have been resolved from shortcuts
                // Example: if \\server\movies exists, then strip out \\server\movies\action
                if (isPhysicalRoot)
                {
                    files = NormalizeRootPathList(files).ToArray();
                }

                args.FileSystemChildren = files;
            }

            // Filter content based on ignore rules
            if (args.IsDirectory)
            {
                var filtered = args.GetActualFileSystemChildren().ToArray();
                args.FileSystemChildren = filtered ?? [];
            }

            return ResolveItem(args, resolvers);
        }

        public bool IgnoreFile(FileSystemMetadata file, BaseItem? parent)
            => EntityResolutionIgnoreRules.Any(r => r.ShouldIgnore(file, parent));

        public List<FileSystemMetadata> NormalizeRootPathList(IEnumerable<FileSystemMetadata> paths)
        {
            var originalList = paths.ToList();

            var list = originalList.Where(i => i.IsDirectory)
                .Select(i => Path.TrimEndingDirectorySeparator(i.FullName))
                .Distinct()
                .ToList();

            var dupes = list.Where(subPath => !subPath.EndsWith(":\\", StringComparison.Ordinal) && list.Any(i => _fileSystem.ContainsSubPath(i, subPath)))
                .ToList();

            foreach (var dupe in dupes)
            {
                _logger.LogInformation("Found duplicate path: {0}", dupe);
            }

            var newList = list.Except(dupes, StringComparer.Ordinal).Select(_fileSystem.GetDirectoryInfo).ToList();
            newList.AddRange(originalList.Where(i => !i.IsDirectory));
            return newList;
        }

        public IEnumerable<BaseItem> ResolvePaths(IEnumerable<FileSystemMetadata> files, IDirectoryService directoryService, Folder parent, LibraryOptions libraryOptions, CollectionType? collectionType = null)
        {
            return ResolvePaths(files, directoryService, parent, libraryOptions, collectionType, EntityResolvers);
        }

        public IEnumerable<BaseItem> ResolvePaths(
            IEnumerable<FileSystemMetadata> files,
            IDirectoryService directoryService,
            Folder parent,
            LibraryOptions libraryOptions,
            CollectionType? collectionType,
            IItemResolver[] resolvers)
        {
            var fileList = files.Where(i => !IgnoreFile(i, parent)).ToList();

            if (parent is not null)
            {
                var multiItemResolvers = resolvers is null ? MultiItemResolvers : resolvers.OfType<IMultiItemResolver>();

                foreach (var resolver in multiItemResolvers)
                {
                    var result = resolver.ResolveMultiple(parent, fileList, collectionType, directoryService);

                    if (result?.Items.Count > 0)
                    {
                        var items = result.Items;
                        items.RemoveAll(item => !ResolverHelper.SetInitialItemValues(item, parent, this, directoryService));
                        items.AddRange(ResolveFileList(result.ExtraFiles, directoryService, parent, collectionType, resolvers, libraryOptions));
                        return items;
                    }
                }
            }

            return ResolveFileList(fileList, directoryService, parent, collectionType, resolvers, libraryOptions);
        }

        private IEnumerable<BaseItem> ResolveFileList(
            IReadOnlyList<FileSystemMetadata> fileList,
            IDirectoryService directoryService,
            Folder? parent,
            CollectionType? collectionType,
            IItemResolver[]? resolvers,
            LibraryOptions libraryOptions)
        {
            // Given that fileList is a list we can save enumerator allocations by indexing
            for (var i = 0; i < fileList.Count; i++)
            {
                var file = fileList[i];
                BaseItem? result = null;
                try
                {
                    result = ResolvePath(file, directoryService, resolvers, parent, collectionType, libraryOptions);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error resolving path {Path}", file.FullName);
                }

                if (result is not null)
                {
                    yield return result;
                }
            }
        }

        /// <summary>
        /// Creates the root media folder.
        /// </summary>
        /// <returns>AggregateFolder.</returns>
        /// <exception cref="InvalidOperationException">Cannot create the root folder until plugins have loaded.</exception>
        public AggregateFolder CreateRootFolder()
        {
            var rootFolderPath = _configurationManager.ApplicationPaths.RootFolderPath;

            var rootFolder = GetItemById(GetNewItemId(rootFolderPath, typeof(AggregateFolder))) as AggregateFolder ??
                             (ResolvePath(_fileSystem.GetDirectoryInfo(rootFolderPath)) as Folder ?? throw new InvalidOperationException("Something went very wong"))
                             .DeepCopy<Folder, AggregateFolder>();

            // In case program data folder was moved
            if (!string.Equals(rootFolder.Path, rootFolderPath, StringComparison.Ordinal))
            {
                _logger.LogInformation("Resetting root folder path to {0}", rootFolderPath);
                rootFolder.Path = rootFolderPath;
            }

            // Add in the plug-in folders
            var path = Path.Combine(_configurationManager.ApplicationPaths.DataPath, "playlists");

            var info = Directory.CreateDirectory(path);
            Folder folder = new PlaylistsFolder
            {
                Path = path,
                DateCreated = info.CreationTimeUtc,
                DateModified = info.LastWriteTimeUtc,
            };

            if (folder.Id.IsEmpty())
            {
                folder.Id = GetNewItemId(folder.Path, folder.GetType());
            }

            var dbItem = GetItemById(folder.Id) as BasePluginFolder;

            if (dbItem is not null && string.Equals(dbItem.Path, folder.Path, StringComparison.OrdinalIgnoreCase))
            {
                folder = dbItem;
            }

            if (!folder.ParentId.Equals(rootFolder.Id))
            {
                rootFolder.UpdateToRepositoryAsync(ItemUpdateType.MetadataImport, CancellationToken.None).GetAwaiter().GetResult();
                folder.ParentId = rootFolder.Id;
                folder.UpdateToRepositoryAsync(ItemUpdateType.MetadataImport, CancellationToken.None).GetAwaiter().GetResult();
            }

            rootFolder.AddVirtualChild(folder);

            RegisterItem(folder);

            return rootFolder;
        }

        public Folder GetUserRootFolder()
        {
            if (_userRootFolder is null)
            {
                lock (_userRootFolderSyncLock)
                {
                    if (_userRootFolder is null)
                    {
                        var userRootPath = _configurationManager.ApplicationPaths.DefaultUserViewsPath;

                        _logger.LogDebug("Creating userRootPath at {Path}", userRootPath);
                        Directory.CreateDirectory(userRootPath);

                        var newItemId = GetNewItemId(userRootPath, typeof(UserRootFolder));
                        UserRootFolder? tmpItem = null;
                        try
                        {
                            tmpItem = GetItemById(newItemId) as UserRootFolder;
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Error creating UserRootFolder {Path}", newItemId);
                        }

                        if (tmpItem is null)
                        {
                            _logger.LogDebug("Creating new userRootFolder with DeepCopy");
                            tmpItem = (ResolvePath(_fileSystem.GetDirectoryInfo(userRootPath)) as Folder ?? throw new InvalidOperationException("Failed to get user root path"))
                                        .DeepCopy<Folder, UserRootFolder>();
                        }

                        // In case program data folder was moved
                        if (!string.Equals(tmpItem.Path, userRootPath, StringComparison.Ordinal))
                        {
                            _logger.LogInformation("Resetting user root folder path to {0}", userRootPath);
                            tmpItem.Path = userRootPath;
                        }

                        _userRootFolder = tmpItem;
                        _logger.LogDebug("Setting userRootFolder: {Folder}", _userRootFolder);
                    }
                }
            }

            return _userRootFolder;
        }

        /// <inheritdoc />
        public BaseItem? FindByPath(string path, bool? isFolder)
        {
            // If this returns multiple items it could be tricky figuring out which one is correct.
            // In most cases, the newest one will be and the others obsolete but not yet cleaned up
            ArgumentException.ThrowIfNullOrEmpty(path);

            var query = new InternalItemsQuery
            {
                Path = path,
                IsFolder = isFolder,
                OrderBy = [(ItemSortBy.DateCreated, SortOrder.Descending)],
                Limit = 1,
                DtoOptions = new DtoOptions(true)
            };

            return GetItemList(query)
                .FirstOrDefault();
        }

        /// <inheritdoc />
        public Person? GetPerson(string name)
        {
            var path = Person.GetPath(name);
            var id = GetItemByNameId<Person>(path);
            if (GetItemById(id) is Person item)
            {
                return item;
            }

            // The id hashes the name as written, so a different spelling hashes elsewhere. Only the id
            // is read here, and the full item is loaded by it.
            var spellingId = GetItemIds(new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Person],
                Name = name,
                OrderBy = [(ItemSortBy.DateCreated, SortOrder.Ascending)],
                Limit = 1
            }).FirstOrDefault();

            return spellingId.IsEmpty() ? null : GetItemById(spellingId) as Person;
        }

        /// <summary>
        /// Gets the studio.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <returns>Task{Studio}.</returns>
        public Studio GetStudio(string name)
        {
            return CreateItemByName<Studio>(Studio.GetPath, name, new DtoOptions(true));
        }

        public Guid GetStudioId(string name)
        {
            return GetItemByNameId<Studio>(Studio.GetPath(name));
        }

        public Guid GetGenreId(string name)
        {
            return GetItemByNameId<Genre>(Genre.GetPath(name));
        }

        public Guid GetMusicGenreId(string name)
        {
            return GetItemByNameId<MusicGenre>(MusicGenre.GetPath(name));
        }

        /// <summary>
        /// Gets the genre.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <returns>Task{Genre}.</returns>
        public Genre GetGenre(string name)
        {
            return CreateItemByName<Genre>(Genre.GetPath, name, new DtoOptions(true));
        }

        /// <summary>
        /// Gets the music genre.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <returns>Task{MusicGenre}.</returns>
        public MusicGenre GetMusicGenre(string name)
        {
            return CreateItemByName<MusicGenre>(MusicGenre.GetPath, name, new DtoOptions(true));
        }

        /// <summary>
        /// Gets the year.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <returns>Task{Year}.</returns>
        public Year GetYear(int value)
        {
            if (value <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Years less than or equal to 0 are invalid.");
            }

            var name = value.ToString(CultureInfo.InvariantCulture);

            return CreateItemByName<Year>(Year.GetPath, name, new DtoOptions(true));
        }

        /// <summary>
        /// Gets a Genre.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <returns>Task{Genre}.</returns>
        public MusicArtist GetArtist(string name)
        {
            return GetArtist(name, new DtoOptions(true));
        }

        public IReadOnlyDictionary<string, MusicArtist[]> GetArtists(IReadOnlyList<string> names)
        {
            return _linkedChildrenService.FindArtists(names);
        }

        public MusicArtist GetArtist(string name, DtoOptions options)
        {
            return CreateItemByName<MusicArtist>(MusicArtist.GetPath, name, options);
        }

        /// <inheritdoc />
        public IReadOnlyDictionary<Guid, ItemByNameLinks> GetItemByNameLinks(IReadOnlyList<Guid> itemIds)
        {
            return _itemRepository.GetItemByNameLinks(itemIds);
        }

        /// <inheritdoc />
        public void ResolveItemByNameLinks(IReadOnlyList<BaseItem> items)
        {
            ArgumentNullException.ThrowIfNull(items);

            // Keyed on the clean name, so two spellings stay one genre. Holds the item rather than its
            // id, because every mention gets to teach it the ids its provider knows it by.
            var resolved = new Dictionary<(BaseItemKind Kind, string CleanName), BaseItem?>();
            var learned = new List<BaseItem>();

            BaseItem? Resolve(BaseItemKind kind, string name, ItemByNameInfo? info)
            {
                BaseItem? item;
                var key = (kind, name.GetCleanValue());
                if (!resolved.TryGetValue(key, out var memoised))
                {
                    item = ResolveByNameItem(kind, name, info);
                    resolved[key] = item;
                }
                else if (memoised is null || memoised.FindConflictingProvider(info?.ProviderIds) is null)
                {
                    item = memoised;
                }
                else
                {
                    // The ids this one carries belong to something else, so it does not get what the
                    // name resolved to before. Left out of the memo, which the plain name still owns.
                    item = ResolveByNameItem(kind, name, info);
                }

                // Every mention, not only the one that resolved it: the first may have carried no ids
                // at all, and then nothing would ever be learned from the ones that follow.
                if (item is not null && LearnProviderIds(item, info))
                {
                    learned.Add(item);
                }

                return item;
            }

            // The infos are never stored, so an item read back from the library carries none. Resolving its
            // names afresh would move a link a provider id once decided onto the oldest item of that name.
            var currentLinks = _itemRepository.GetItemByNameLinks(items.Select(e => e.Id).ToList());

            Guid ResolveName(BaseItemKind kind, string name, ItemByNameInfo? info, IReadOnlyList<NameGuidPair>? current)
            {
                var cleanName = name.GetCleanValue();
                var linked = current?.FirstOrDefault(e => string.Equals(e.Name?.GetCleanValue(), cleanName, StringComparison.Ordinal));
                if (linked is not null
                    && (info is null || info.ProviderIds.Count == 0 || GetItemById(linked.Id)?.FindConflictingProvider(info.ProviderIds) is null))
                {
                    return linked.Id;
                }

                return Resolve(kind, name, info)?.Id ?? Guid.Empty;
            }

            foreach (var item in items)
            {
                var genreKind = item is IHasMusicGenres ? BaseItemKind.MusicGenre : BaseItemKind.Genre;
                var genreInfos = ByName(item.GenreInfos);
                var studioInfos = ByName(item.StudioInfos);
                var current = currentLinks.GetValueOrDefault(item.Id);

                item.GenreItemIds = ResolveByNameIds(
                    item.Genres,
                    name => ResolveName(genreKind, name, genreInfos.GetValueOrDefault(name), current?.Genres));

                item.StudioItemIds = ResolveByNameIds(
                    item.Studios,
                    name => ResolveName(BaseItemKind.Studio, name, studioInfos.GetValueOrDefault(name), current?.Studios));
            }

            // Saved directly, because CreateItems raises ItemAdded for an item that already exists.
            if (learned.Count > 0)
            {
                _persistenceService.SaveItems(learned, CancellationToken.None);
            }
        }

        private static Dictionary<string, ItemByNameInfo> ByName(IReadOnlyList<ItemByNameInfo> infos)
        {
            if (infos is null || infos.Count == 0)
            {
                return [];
            }

            var byName = new Dictionary<string, ItemByNameInfo>(infos.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var info in infos)
            {
                if (info?.Name is not null)
                {
                    byName[info.Name] = info;
                }
            }

            return byName;
        }

        private static IReadOnlyList<Guid> ResolveByNameIds(string[] names, Func<string, Guid> resolve)
        {
            if (names is null || names.Length == 0)
            {
                return [];
            }

            var ids = new List<Guid>(names.Length);
            foreach (var name in names)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var id = resolve(name);
                if (!id.IsEmpty() && !ids.Contains(id))
                {
                    ids.Add(id);
                }
            }

            return ids;
        }

        private BaseItem? ResolveByNameItem(BaseItemKind kind, string name, ItemByNameInfo? info)
        {
            try
            {
                // Not for genres: their ids are the same in every language and the names are not, so an
                // id would merge a French library's genre into an English one. For them it only tells
                // apart two items of one name, below.
                if (kind == BaseItemKind.Studio)
                {
                    var byProvider = FindByProviderIds(info?.ProviderIds, kind);
                    if (byProvider is not null)
                    {
                        return byProvider;
                    }
                }

                // Clean name before creating one: a new item takes its id from the spelling and would
                // split a genre the library already holds.

                var cleanName = name.GetCleanValue();
                var cached = CachedByNameItem(kind, cleanName);
                if (cached is not null && cached.FindConflictingProvider(info?.ProviderIds) is null)
                {
                    return cached;
                }

                var named = FindByCleanName(kind, name);
                var item = named.FirstOrDefault(e => e.FindConflictingProvider(info?.ProviderIds) is null);
                if (item is null && named.Count > 0)
                {
                    // Every item of this name belongs to something else, so file this one under its own
                    // id. Not cached: the plain name still belongs to the one that was there first.
                    var conflict = named[0].FindConflictingProvider(info!.ProviderIds);
                    if (conflict is not null)
                    {
                        return GetOrCreateByNameItem(kind, name, GetIdentitySuffix(conflict, info!.ProviderIds[conflict]));
                    }
                }

                item ??= GetOrCreateByNameItem(kind, name, null);
                _byNameCache[(kind, cleanName)] = item.Id;

                return item;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to get or create {Kind} {Name}", kind, name);
                return null;
            }
        }

        // The by-name item a clean name last resolved to, so a scan does not re-query for the same
        // handful of genres on every chunk of items it saves.
        private BaseItem? CachedByNameItem(BaseItemKind kind, string cleanName)
        {
            if (!_byNameCache.TryGetValue((kind, cleanName), out var id))
            {
                return null;
            }

            // Verified rather than trusted: the entry outlives a rename or a delete that went around
            // the invalidation, and handing back the wrong item would move links onto it.
            var item = GetItemById(id);
            if (item is not null && string.Equals(item.Name?.GetCleanValue(), cleanName, StringComparison.Ordinal))
            {
                return item;
            }

            _byNameCache.TryRemove((kind, cleanName), out _);
            return null;
        }

        private static bool IsByNameLinkItem(BaseItem item)
        {
            return item is Genre or MusicGenre or Studio;
        }

        private static BaseItemKind? ByNameLinkKind(BaseItem item)
        {
            return item switch
            {
                Genre => BaseItemKind.Genre,
                MusicGenre => BaseItemKind.MusicGenre,
                Studio => BaseItemKind.Studio,
                _ => null
            };
        }

        // A renamed genre or studio keeps the items it is on, but each of those still carries the old
        // spelling in its own name list: the DTO would report both, a filter by the new name would miss
        // them, and the next save of one would resolve the old spelling to a second by-name item.
        // Anything that goes wrong is left to the caller: a rename is asked for, so it either lands or
        // the request fails, rather than half of it being written and reported as done.
        private void PropagateByNameRenames(IReadOnlyList<BaseItem> items)
        {
            foreach (var item in items)
            {
                var kind = ByNameLinkKind(item);
                if (kind is null || string.IsNullOrEmpty(item.Name))
                {
                    continue;
                }

                var rename = _itemRepository.RenameByNameLinks(item.Id, kind.Value, item.Name);
                if (rename.PreviousName is null)
                {
                    continue;
                }

                _logger.LogInformation(
                    "Renamed {Kind} {PreviousName} to {Name} on the {Count} items carrying it",
                    kind.Value,
                    rename.PreviousName,
                    item.Name,
                    rename.ItemIds.Count);

                // The rows are rewritten behind whatever is holding these items, so a copy kept in
                // memory would write the name back out the next time anything saves it.
                foreach (var id in rename.ItemIds)
                {
                    _cache.TryRemove(id, out _);
                }

                // Including the ones about to be saved from memory in this same batch, which would
                // otherwise be written back carrying the name that was just replaced.
                CarryRenameInMemory(items, kind.Value, rename.PreviousName, item.Name!);
            }
        }

        private static void CarryRenameInMemory(IReadOnlyList<BaseItem> items, BaseItemKind kind, string previousName, string newName)
        {
            var isStudio = kind == BaseItemKind.Studio;

            foreach (var item in items)
            {
                var names = isStudio ? item.Studios : item.Genres;
                if (names.Length == 0)
                {
                    continue;
                }

                // Every spelling that resolved to the item, not only the one it is named by.
                var previousCleanName = previousName.GetCleanValue();
                var changed = false;
                for (var i = 0; i < names.Length; i++)
                {
                    if (string.Equals(names[i].GetCleanValue(), previousCleanName, StringComparison.Ordinal))
                    {
                        names[i] = newName;
                        changed = true;
                    }
                }

                if (!changed)
                {
                    continue;
                }

                var deduplicated = names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (isStudio)
                {
                    item.Studios = deduplicated;
                }
                else
                {
                    item.Genres = deduplicated;
                }
            }
        }

        // Dropped whole rather than entry by entry: a rename moves an item between two keys, and these
        // items change rarely enough that rebuilding lazily costs less than tracking the moves.
        private void InvalidateByNameCache(IEnumerable<BaseItem> items)
        {
            foreach (var item in items)
            {
                if (IsByNameLinkItem(item))
                {
                    _byNameCache.Clear();
                    return;
                }
            }
        }

        private BaseItem GetOrCreateByNameItem(BaseItemKind kind, string name, string? identitySuffix)
        {
            var options = new DtoOptions(true);
            return kind switch
            {
                BaseItemKind.Studio => CreateItemByName<Studio>(Studio.GetPath, name, options, identitySuffix),
                BaseItemKind.MusicGenre => CreateItemByName<MusicGenre>(MusicGenre.GetPath, name, options, identitySuffix),
                _ => CreateItemByName<Genre>(Genre.GetPath, name, options, identitySuffix)
            };
        }

        private static bool LearnProviderIds(BaseItem item, ItemByNameInfo? info)
        {
            if (info is null || info.ProviderIds.Count == 0)
            {
                return false;
            }

            var learned = false;
            foreach (var (provider, value) in info.ProviderIds)
            {
                // Only ids the item lacks: overwriting a disagreeing one hands it another entity's identity.
                if (string.IsNullOrWhiteSpace(provider)
                    || string.IsNullOrWhiteSpace(value)
                    || !string.IsNullOrEmpty(item.GetProviderId(provider)))
                {
                    continue;
                }

                item.SetProviderId(provider, value);
                learned = true;
            }

            if (learned)
            {
                item.DateLastSaved = DateTime.UtcNow;
            }

            return learned;
        }

        private T CreateItemByName<T>(Func<string, string> getPathFn, string name, DtoOptions options, string? identitySuffix = null)
            where T : BaseItem, new()
        {
            // With a suffix every artist of this name belongs to somebody else, so none of them will do.
            if (typeof(T) == typeof(MusicArtist) && identitySuffix is null)
            {
                var existing = GetItemList(new InternalItemsQuery
                {
                    IncludeItemTypes = [BaseItemKind.MusicArtist],
                    Name = name,
                    DtoOptions = options
                }).Cast<MusicArtist>()
                .OrderBy(i => i.IsAccessedByName ? 1 : 0)
                .Cast<T>()
                .FirstOrDefault();

                if (existing is not null)
                {
                    return existing;
                }
            }

            // Into the path only: the name stays what the entity is called, and the id follows the folder.
            var path = getPathFn(name + identitySuffix);
            var id = GetItemByNameId<T>(path);
            if (GetItemById(id) is T existingItem)
            {
                return existingItem;
            }

            // Looked up again under the lock: a parallel scan reaching the same new name would insert
            // the same id twice, and the writer decides insert against update from a read of its own.
            lock (_byNameCreationLock)
            {
                if (GetItemById(id) is T raced)
                {
                    return raced;
                }

                var info = Directory.CreateDirectory(path);
                var item = new T
                {
                    Name = name,
                    Id = id,
                    DateCreated = info.CreationTimeUtc,
                    DateModified = info.LastWriteTimeUtc,
                    Path = path
                };

                CreateItem(item, null);

                return item;
            }
        }

        private Guid GetItemByNameId<T>(string path)
              where T : BaseItem, new()
        {
            var forceCaseInsensitiveId = _configurationManager.Configuration.EnableNormalizedItemByNameIds;
            return GetNewItemIdInternal(path, typeof(T), forceCaseInsensitiveId);
        }

        /// <summary>
        /// Reloads the root media folder.
        /// </summary>
        /// <param name="progress">The progress.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>Task.</returns>
        public Task ValidateMediaLibrary(IProgress<double> progress, CancellationToken cancellationToken)
        {
            // Just run the scheduled task so that the user can see it
            _taskManager.CancelIfRunningAndQueue<RefreshMediaLibraryTask>();

            return Task.CompletedTask;
        }

        /// <summary>
        /// Validates the media library internal.
        /// </summary>
        /// <param name="progress">The progress.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task ValidateMediaLibraryInternal(IProgress<double> progress, CancellationToken cancellationToken)
        {
            IsScanRunning = true;
            ClearIgnoreRuleCache();
            LibraryMonitor.Stop();

            try
            {
                await PerformLibraryValidation(progress, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ClearIgnoreRuleCache();
                LibraryMonitor.Start();
                IsScanRunning = false;
            }
        }

        public async Task ValidateTopLibraryFolders(CancellationToken cancellationToken, bool removeRoot = false)
        {
            ClearIgnoreRuleCache();
            RootFolder.Children = null;
            await RootFolder.RefreshMetadata(cancellationToken).ConfigureAwait(false);

            // Start by just validating the children of the root, but go no further
            await RootFolder.ValidateChildren(
                new Progress<double>(),
                new MetadataRefreshOptions(new DirectoryService(_fileSystem)),
                recursive: false,
                allowRemoveRoot: removeRoot,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var rootFolder = GetUserRootFolder();
            rootFolder.Children = null;

            await rootFolder.RefreshMetadata(cancellationToken).ConfigureAwait(false);

            await rootFolder.ValidateChildren(
                new Progress<double>(),
                new MetadataRefreshOptions(new DirectoryService(_fileSystem)),
                recursive: false,
                allowRemoveRoot: removeRoot,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            // Quickly scan CollectionFolders for changes
            var toDelete = new List<Guid>();
            foreach (var child in rootFolder.Children!.OfType<Folder>())
            {
                // If the user has somehow deleted the collection directory, remove the metadata from the database.
                if (child is CollectionFolder collectionFolder && !Directory.Exists(collectionFolder.Path))
                {
                    toDelete.Add(collectionFolder.Id);
                }
                else
                {
                    await child.RefreshMetadata(cancellationToken).ConfigureAwait(false);
                }
            }

            if (toDelete.Count > 0)
            {
                _persistenceService.DeleteItem(toDelete.ToArray());
            }

            ClearIgnoreRuleCache();
        }

        /// <inheritdoc />
        public void ClearIgnoreRuleCache()
        {
            _dotIgnoreIgnoreRule.ClearDirectoryCache();
        }

        private async Task PerformLibraryValidation(IProgress<double> progress, CancellationToken cancellationToken)
        {
            _logger.LogInformation("Validating media library");

            await ValidateTopLibraryFolders(cancellationToken).ConfigureAwait(false);

            var innerProgress = new Progress<double>(pct => progress.Report(pct * 0.96));

            // Validate the entire media library
            await RootFolder.ValidateChildren(innerProgress, new MetadataRefreshOptions(new DirectoryService(_fileSystem)), recursive: true, cancellationToken: cancellationToken).ConfigureAwait(false);

            progress.Report(96);

            innerProgress = new Progress<double>(pct => progress.Report(96 + (pct * .04)));

            await RunPostScanTasks(innerProgress, cancellationToken).ConfigureAwait(false);

            progress.Report(100);
        }

        /// <summary>
        /// Runs the post scan tasks.
        /// </summary>
        /// <param name="progress">The progress.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>Task.</returns>
        private async Task RunPostScanTasks(IProgress<double> progress, CancellationToken cancellationToken)
        {
            var tasks = PostScanTasks;

            var numComplete = 0;
            var numTasks = tasks.Length;

            _logger.LogInformation("Running {TaskCount} post-scan task(s)", numTasks);

            var phaseStart = Stopwatch.GetTimestamp();

            foreach (var task in tasks)
            {
                // Prevent access to modified closure
                var currentNumComplete = numComplete;

                var innerProgress = new Progress<double>(pct =>
                {
                    double innerPercent = pct;
                    innerPercent /= 100;
                    innerPercent += currentNumComplete;

                    innerPercent /= numTasks;
                    innerPercent *= 100;

                    progress.Report(innerPercent);
                });

                var taskName = task.GetType().Name;
                var taskStart = Stopwatch.GetTimestamp();

                _logger.LogInformation(
                    "Running post-scan task {TaskNumber}/{TaskCount}: {TaskName}",
                    currentNumComplete + 1,
                    numTasks,
                    taskName);

                try
                {
                    await task.Run(innerProgress, cancellationToken).ConfigureAwait(false);

                    var elapsed = Stopwatch.GetElapsedTime(taskStart);
                    _logger.LogInformation(
                        "Post-scan task {TaskName} completed after {Minutes} minute(s) and {Seconds} seconds",
                        taskName,
                        Math.Truncate(elapsed.TotalMinutes),
                        elapsed.Seconds);
                }
                catch (OperationCanceledException)
                {
                    var elapsed = Stopwatch.GetElapsedTime(taskStart);
                    _logger.LogInformation(
                        "Post-scan task {TaskName} cancelled after {Minutes} minute(s) and {Seconds} seconds",
                        taskName,
                        Math.Truncate(elapsed.TotalMinutes),
                        elapsed.Seconds);
                    throw;
                }
                catch (Exception ex)
                {
                    var elapsed = Stopwatch.GetElapsedTime(taskStart);
                    _logger.LogError(
                        ex,
                        "Post-scan task {TaskName} failed after {Minutes} minute(s) and {Seconds} seconds",
                        taskName,
                        Math.Truncate(elapsed.TotalMinutes),
                        elapsed.Seconds);
                }

                numComplete++;
                double percent = numComplete;
                percent /= numTasks;
                progress.Report(percent * 100);
            }

            var phaseElapsed = Stopwatch.GetElapsedTime(phaseStart);
            _logger.LogInformation(
                "All post-scan tasks completed after {Minutes} minute(s) and {Seconds} seconds",
                Math.Truncate(phaseElapsed.TotalMinutes),
                phaseElapsed.Seconds);

            progress.Report(100);
        }

        /// <summary>
        /// Gets the default view.
        /// </summary>
        /// <returns>IEnumerable{VirtualFolderInfo}.</returns>
        public List<VirtualFolderInfo> GetVirtualFolders()
        {
            return GetVirtualFolders(false);
        }

        public List<VirtualFolderInfo> GetVirtualFolders(bool includeRefreshState)
        {
            _logger.LogDebug("Getting topLibraryFolders");
            var topLibraryFolders = GetUserRootFolder().Children.ToList();

            _logger.LogDebug("Getting refreshQueue");
            var refreshQueue = includeRefreshState ? ProviderManager.GetRefreshQueue() : null;

            return _fileSystem.GetDirectoryPaths(_configurationManager.ApplicationPaths.DefaultUserViewsPath)
                .Select(dir => GetVirtualFolderInfo(dir, topLibraryFolders, refreshQueue))
                .ToList();
        }

        private VirtualFolderInfo GetVirtualFolderInfo(string dir, List<BaseItem> allCollectionFolders, HashSet<Guid>? refreshQueue)
        {
            var info = new VirtualFolderInfo
            {
                Name = Path.GetFileName(dir),

                Locations = GetVirtualFolderLocations(dir).Order().ToArray(),

                CollectionType = GetCollectionType(dir)
            };

            var libraryFolder = allCollectionFolders.FirstOrDefault(i => string.Equals(i.Path, dir, StringComparison.OrdinalIgnoreCase));
            if (libraryFolder is not null)
            {
                var libraryFolderId = libraryFolder.Id.ToString("N", CultureInfo.InvariantCulture);
                info.ItemId = libraryFolderId;
                if (libraryFolder.HasImage(ImageType.Primary))
                {
                    info.PrimaryImageItemId = libraryFolderId;
                }

                info.LibraryOptions = GetLibraryOptions(libraryFolder);

                if (refreshQueue is not null)
                {
                    info.RefreshProgress = libraryFolder.GetRefreshProgress();

                    info.RefreshStatus = info.RefreshProgress.HasValue ? "Active" : refreshQueue.Contains(libraryFolder.Id) ? "Queued" : "Idle";
                }
            }

            return info;
        }

        private IEnumerable<string> GetVirtualFolderLocations(string dir)
        {
            return _fileSystem.GetFilePaths(dir, false)
                .Where(i => Path.GetExtension(i.AsSpan()).Equals(ShortcutFileExtension, StringComparison.OrdinalIgnoreCase))
                .Select(i =>
                {
                    try
                    {
                        return _appHost.ExpandVirtualPath(_fileSystem.ResolveShortcut(i));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error resolving shortcut file {File}", i);
                        return null;
                    }
                })
                .OfType<string>();
        }

        // Reads the .mblink files directly; going through RootFolder.Children would re-enter the resolver.
        private IEnumerable<string> GetLibraryRootPaths()
        {
            // root/default only exists once the user root folder or a library has been created
            var userViewsPath = _configurationManager.ApplicationPaths.DefaultUserViewsPath;
            if (!_fileSystem.DirectoryExists(userViewsPath))
            {
                return [];
            }

            return _fileSystem.GetDirectoryPaths(userViewsPath)
                .SelectMany(GetVirtualFolderLocations);
        }

        private CollectionTypeOptions? GetCollectionType(string path)
        {
            var files = _fileSystem.GetFilePaths(path, [".collection"], true, false);
            foreach (ReadOnlySpan<char> file in files)
            {
                if (Enum.TryParse<CollectionTypeOptions>(Path.GetFileNameWithoutExtension(file), true, out var res))
                {
                    return res;
                }
            }

            return null;
        }

        /// <inheritdoc />
        public BaseItem? GetItemById(Guid id)
        {
            if (id.IsEmpty())
            {
                throw new ArgumentException("Guid can't be empty", nameof(id));
            }

            if (_cache.TryGet(id, out var item))
            {
                return item;
            }

            item = RetrieveItem(id);

            if (item is not null)
            {
                RegisterItem(item);
            }

            return item;
        }

        /// <inheritdoc />
        public T? GetItemById<T>(Guid id)
            where T : BaseItem
        {
            var item = GetItemById(id);
            if (item is T typedItem)
            {
                return typedItem;
            }

            return null;
        }

        /// <inheritdoc />
        public T? GetItemById<T>(Guid id, Guid userId)
            where T : BaseItem
        {
            var user = userId.IsEmpty() ? null : _userManager.GetUserById(userId);
            return GetItemById<T>(id, user);
        }

        /// <inheritdoc />
        public T? GetItemById<T>(Guid id, User? user)
            where T : BaseItem
        {
            var item = GetItemById<T>(id);
            return ItemIsVisible(item, user) ? item : null;
        }

        public IReadOnlyList<BaseItem> GetItemList(InternalItemsQuery query, bool allowExternalContent)
        {
            if (query.Recursive && !query.ParentId.IsEmpty())
            {
                var parent = GetItemById(query.ParentId);
                if (parent is not null)
                {
                    SetTopParentIdsOrAncestors(query, [parent]);
                }
            }

            if (query.User is not null)
            {
                AddUserToQuery(query, query.User, allowExternalContent);
            }

            return _itemRepository.GetItemList(query);
        }

        public IReadOnlyList<BaseItem> GetItemList(InternalItemsQuery query)
        {
            return GetItemList(query, true);
        }

        public int GetCount(InternalItemsQuery query)
        {
            if (query.Recursive && !query.ParentId.IsEmpty())
            {
                var parent = GetItemById(query.ParentId);
                if (parent is not null)
                {
                    SetTopParentIdsOrAncestors(query, [parent]);
                }
            }

            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            return _countService.GetCount(query);
        }

        public ItemCounts GetItemCounts(InternalItemsQuery query)
        {
            if (query.Recursive && !query.ParentId.IsEmpty())
            {
                var parent = GetItemById(query.ParentId);
                if (parent is not null)
                {
                    SetTopParentIdsOrAncestors(query, [parent]);
                }
            }

            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            return _countService.GetItemCounts(query);
        }

        /// <inheritdoc/>
        public ItemCounts GetItemCountsForNameItem(BaseItemKind kind, Guid id, BaseItemKind[] relatedItemKinds, User? user)
        {
            var query = new InternalItemsQuery(user);
            if (user is not null)
            {
                AddUserToQuery(query, user);
            }

            return _countService.GetItemCountsForNameItem(kind, id, relatedItemKinds, query);
        }

        /// <inheritdoc/>
        public Dictionary<Guid, ItemCounts> GetItemCountsForNameItems(BaseItemKind kind, IReadOnlyList<Guid> ids, BaseItemKind[] relatedItemKinds, User? user)
        {
            var query = new InternalItemsQuery(user);
            if (user is not null)
            {
                AddUserToQuery(query, user);
            }

            return _countService.GetItemCountsForNameItems(kind, ids, relatedItemKinds, query);
        }

        public Dictionary<Guid, int> GetChildCountBatch(IReadOnlyList<Guid> parentIds, User? user)
        {
            return _countService.GetChildCountBatch(parentIds, user);
        }

        /// <inheritdoc/>
        public Dictionary<Guid, (int Played, int Total)> GetPlayedAndTotalCountBatch(IReadOnlyList<Guid> folderIds, User user)
        {
            return _countService.GetPlayedAndTotalCountBatch(folderIds, user);
        }

        public IReadOnlyList<BaseItem> GetItemList(InternalItemsQuery query, List<BaseItem> parents)
        {
            SetTopParentIdsOrAncestors(query, parents);

            if (query.AncestorIds.Length == 0 && query.TopParentIds.Length == 0)
            {
                if (query.User is not null)
                {
                    AddUserToQuery(query, query.User);
                }
            }

            return _itemRepository.GetItemList(query);
        }

        public IReadOnlyList<BaseItem> GetLatestItemList(InternalItemsQuery query, IReadOnlyList<BaseItem> parents, CollectionType collectionType)
        {
            SetTopParentIdsOrAncestors(query, parents);

            if (query.AncestorIds.Length == 0 && query.TopParentIds.Length == 0)
            {
                if (query.User is not null)
                {
                    AddUserToQuery(query, query.User);
                }
            }

            return _itemRepository.GetLatestItemList(query, collectionType);
        }

        public IReadOnlyList<string> GetNextUpSeriesKeys(InternalItemsQuery query, IReadOnlyCollection<BaseItem> parents, DateTime dateCutoff)
        {
            SetTopParentIdsOrAncestors(query, parents);

            if (query.AncestorIds.Length == 0 && query.TopParentIds.Length == 0)
            {
                if (query.User is not null)
                {
                    AddUserToQuery(query, query.User);
                }
            }

            return _nextUpService.GetNextUpSeriesKeys(query, dateCutoff);
        }

        /// <inheritdoc />
        public IReadOnlyDictionary<string, MediaBrowser.Controller.Persistence.NextUpEpisodeBatchResult> GetNextUpEpisodesBatch(
            InternalItemsQuery query,
            IReadOnlyList<string> seriesKeys,
            bool includeSpecials,
            bool includeWatchedForRewatching)
        {
            return _nextUpService.GetNextUpEpisodesBatch(query, seriesKeys, includeSpecials, includeWatchedForRewatching);
        }

        public QueryResult<BaseItem> QueryItems(InternalItemsQuery query)
        {
            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            if (query.EnableTotalRecordCount)
            {
                return _itemRepository.GetItems(query);
            }

            return new QueryResult<BaseItem>(
                query.StartIndex,
                null,
                _itemRepository.GetItemList(query));
        }

        public IReadOnlyList<Guid> GetItemIds(InternalItemsQuery query)
        {
            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            return _itemRepository.GetItemIdsList(query);
        }

        public QueryResult<(BaseItem Item, ItemCounts ItemCounts)> GetStudios(InternalItemsQuery query)
        {
            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            SetTopParentOrAncestorIds(query);
            return _itemRepository.GetStudios(query);
        }

        public QueryResult<(BaseItem Item, ItemCounts ItemCounts)> GetGenres(InternalItemsQuery query)
        {
            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            SetTopParentOrAncestorIds(query);
            return _itemRepository.GetGenres(query);
        }

        public QueryResult<(BaseItem Item, ItemCounts ItemCounts)> GetMusicGenres(InternalItemsQuery query)
        {
            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            SetTopParentOrAncestorIds(query);
            return _itemRepository.GetMusicGenres(query);
        }

        public QueryResult<(BaseItem Item, ItemCounts ItemCounts)> GetAllArtists(InternalItemsQuery query)
        {
            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            SetTopParentOrAncestorIds(query);
            return _itemRepository.GetAllArtists(query);
        }

        public QueryResult<(BaseItem Item, ItemCounts ItemCounts)> GetArtists(InternalItemsQuery query)
        {
            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            SetTopParentOrAncestorIds(query);
            return _itemRepository.GetArtists(query);
        }

        private void SetTopParentOrAncestorIds(InternalItemsQuery query)
        {
            var ancestorIds = query.AncestorIds;
            int len = ancestorIds.Length;
            if (len == 0)
            {
                return;
            }

            var parents = new BaseItem[len];
            for (int i = 0; i < len; i++)
            {
                parents[i] = GetItemById(ancestorIds[i]) ?? throw new ArgumentException($"Failed to find parent with id: {ancestorIds[i]}");
                if (parents[i] is not (ICollectionFolder or UserView))
                {
                    return;
                }
            }

            // Optimize by querying against top level views
            var topParentIds = parents.SelectMany(i => GetTopParentIdsForQuery(i, query.User)).ToArray();
            if (topParentIds.Length == 0)
            {
                return;
            }

            query.TopParentIds = topParentIds;
            query.AncestorIds = [];
        }

        public QueryResult<(BaseItem Item, ItemCounts ItemCounts)> GetAlbumArtists(InternalItemsQuery query)
        {
            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            SetTopParentOrAncestorIds(query);
            return _itemRepository.GetAlbumArtists(query);
        }

        public QueryResult<BaseItem> GetItemsResult(InternalItemsQuery query)
        {
            if (query.Recursive && !query.ParentId.IsEmpty())
            {
                var parent = GetItemById(query.ParentId);
                if (parent is not null)
                {
                    SetTopParentIdsOrAncestors(query, [parent]);
                }
            }

            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            if (query.EnableTotalRecordCount)
            {
                return _itemRepository.GetItems(query);
            }

            return new QueryResult<BaseItem>(
                query.StartIndex,
                null,
                _itemRepository.GetItemList(query));
        }

        private void SetTopParentIdsOrAncestors(InternalItemsQuery query, IReadOnlyCollection<BaseItem> parents)
        {
            if (parents.All(i => i is ICollectionFolder || i is UserView))
            {
                // Optimize by querying against top level views
                var topParentIds = parents.SelectMany(i => GetTopParentIdsForQuery(i, query.User)).ToArray();

                if (topParentIds.Length > 0)
                {
                    query.TopParentIds = topParentIds;
                }
                else
                {
                    SetAncestorIds(query, parents);
                }
            }
            else if (parents.Count == 1 && parents.First() is Folder folder
                && (folder is Playlist || folder is BoxSet)
                && folder.LinkedChildren.Length > 0)
            {
                // Playlists and BoxSets store their contents in LinkedChildren and never
                // populate AncestorIds for those items, so a recursive AncestorIds query
                // would return zero rows. Filter by the descendant set instead, which follows
                // the links and keeps descending, so a linked folder contributes what is below
                // it as well - the episodes of a Series added to a collection, for example.
                query.DescendantOfId = folder.Id;
            }
            else
            {
                SetAncestorIds(query, parents);
            }

            query.Parent = null;
        }

        private static void SetAncestorIds(InternalItemsQuery query, IReadOnlyCollection<BaseItem> parents)
        {
            // We need to be able to query from any arbitrary ancestor up the tree
            query.AncestorIds = parents.SelectMany(i => i.GetIdsForAncestorQuery()).ToArray();

            // Prevent searching in all libraries due to empty filter
            if (query.AncestorIds.Length == 0)
            {
                query.AncestorIds = [Guid.NewGuid()];
            }
        }

        private void AddUserToQuery(InternalItemsQuery query, User user, bool allowExternalContent = true)
        {
            if (query.User is null)
            {
                query.SetUser(user);
            }

            if (query.AncestorIds.Length == 0 &&
                query.ParentId.IsEmpty() &&
                query.ChannelIds.Count == 0 &&
                query.TopParentIds.Length == 0 &&
                string.IsNullOrEmpty(query.AncestorWithPresentationUniqueKey) &&
                string.IsNullOrEmpty(query.SeriesPresentationUniqueKey) &&
                query.ItemIds.Length == 0 &&
                query.OwnerIds.Length == 0)
            {
                var userViews = UserViewManager.GetUserViews(new UserViewQuery
                {
                    User = user,
                    IncludeHidden = true,
                    IncludeExternalContent = allowExternalContent
                });

                query.TopParentIds = userViews.SelectMany(i => GetTopParentIdsForQuery(i, user)).ToArray();

                // Prevent searching in all libraries due to empty filter
                if (query.TopParentIds.Length == 0)
                {
                    query.TopParentIds = [Guid.NewGuid()];
                }
            }
        }

        /// <inheritdoc/>
        public void ConfigureUserAccess(InternalItemsQuery query, User user)
        {
            ArgumentNullException.ThrowIfNull(query);
            ArgumentNullException.ThrowIfNull(user);

            AddUserToQuery(query, user);
        }

        private IEnumerable<Guid> GetTopParentIdsForQuery(BaseItem item, User? user)
        {
            if (item is UserView view)
            {
                if (view.ViewType == CollectionType.livetv)
                {
                    return [view.Id];
                }

                // Translate view into folders
                if (!view.DisplayParentId.IsEmpty())
                {
                    var displayParent = GetItemById(view.DisplayParentId);
                    if (displayParent is not null)
                    {
                        return GetTopParentIdsForQuery(displayParent, user);
                    }

                    return [];
                }

                if (!view.ParentId.IsEmpty())
                {
                    var displayParent = GetItemById(view.ParentId);
                    if (displayParent is not null)
                    {
                        return GetTopParentIdsForQuery(displayParent, user);
                    }

                    return [];
                }

                // Handle grouping
                if (user is not null && view.ViewType != CollectionType.unknown && UserView.IsEligibleForGrouping(view.ViewType)
                    && user.GetPreference(PreferenceKind.GroupedFolders).Length > 0)
                {
                    return GetUserRootFolder()
                        .GetChildren(user, true)
                        .OfType<CollectionFolder>()
                        .Where(i => i.CollectionType is null || i.CollectionType == view.ViewType)
                        .Where(i => user.IsFolderGrouped(i.Id))
                        .SelectMany(i => GetTopParentIdsForQuery(i, user));
                }

                return [];
            }

            if (item is CollectionFolder collectionFolder)
            {
                return collectionFolder.PhysicalFolderIds;
            }

            var topParent = item.GetTopParent();
            if (topParent is not null)
            {
                return [topParent.Id];
            }

            return [];
        }

        /// <summary>
        /// Gets the intros.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="user">The user.</param>
        /// <returns>IEnumerable{System.String}.</returns>
        public async Task<IEnumerable<Video>> GetIntros(BaseItem item, User user)
        {
            if (IntroProviders.Length == 0)
            {
                return [];
            }

            var tasks = IntroProviders
                .Select(i => GetIntros(i, item, user));

            var items = await Task.WhenAll(tasks).ConfigureAwait(false);

            return items
                .SelectMany(i => i)
                .Select(ResolveIntro)
                .Where(i => i is not null)!; // null values got filtered out
        }

        /// <summary>
        /// Gets the intros.
        /// </summary>
        /// <param name="provider">The provider.</param>
        /// <param name="item">The item.</param>
        /// <param name="user">The user.</param>
        /// <returns>Task&lt;IEnumerable&lt;IntroInfo&gt;&gt;.</returns>
        private async Task<IEnumerable<IntroInfo>> GetIntros(IIntroProvider provider, BaseItem item, User user)
        {
            try
            {
                return await provider.GetIntros(item, user).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting intros");

                return [];
            }
        }

        /// <summary>
        /// Resolves the intro.
        /// </summary>
        /// <param name="info">The info.</param>
        /// <returns>Video.</returns>
        private Video? ResolveIntro(IntroInfo info)
        {
            Video? video = null;

            if (info.ItemId.HasValue)
            {
                // Get an existing item by Id
                video = GetItemById(info.ItemId.Value) as Video;

                if (video is null)
                {
                    _logger.LogError("Unable to locate item with Id {ID}.", info.ItemId.Value);
                }
            }
            else if (!string.IsNullOrEmpty(info.Path))
            {
                try
                {
                    // Try to resolve the path into a video
                    video = ResolvePath(_fileSystem.GetFileSystemInfo(info.Path)) as Video;

                    if (video is null)
                    {
                        _logger.LogError("Intro resolver returned null for {Path}.", info.Path);
                    }
                    else
                    {
                        // Pull the saved db item that will include metadata
                        var dbItem = GetItemById(video.Id) as Video;

                        if (dbItem is not null)
                        {
                            video = dbItem;
                        }
                        else
                        {
                            return null;
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error resolving path {Path}.", info.Path);
                }
            }
            else
            {
                _logger.LogError("IntroProvider returned an IntroInfo with null Path and ItemId.");
            }

            return video;
        }

        /// <inheritdoc />
        public IEnumerable<Guid> GetLocalAlternateVersionIds(Video video)
        {
            ArgumentNullException.ThrowIfNull(video);

            var linkedIds = _linkedChildrenService.GetLinkedChildrenIds(video.Id, (int)MediaBrowser.Controller.Entities.LinkedChildType.LocalAlternateVersion);
            if (linkedIds.Count > 0)
            {
                return linkedIds;
            }

            return [];
        }

        /// <inheritdoc />
        public IEnumerable<Video> GetLinkedAlternateVersions(Video video)
        {
            ArgumentNullException.ThrowIfNull(video);

            var linkedIds = _linkedChildrenService.GetLinkedChildrenIds(video.Id, (int)MediaBrowser.Controller.Entities.LinkedChildType.LinkedAlternateVersion);
            if (linkedIds.Count > 0)
            {
                return linkedIds
                    .Select(id => GetItemById(id))
                    .Where(i => i is not null)
                    .OfType<Video>()
                    .OrderBy(i => i.SortName);
            }

            return [];
        }

        /// <inheritdoc />
        public IReadOnlySet<Guid> GetItemIdsWithAlternateVersions(IReadOnlyList<Guid> itemIds)
        {
            return _linkedChildrenService.GetItemIdsWithAlternateVersions(itemIds);
        }

        /// <inheritdoc />
        public void UpsertLinkedChild(Guid parentId, Guid childId, MediaBrowser.Controller.Entities.LinkedChildType childType)
        {
            _linkedChildrenService.UpsertLinkedChild(parentId, childId, childType);
        }

        /// <inheritdoc />
        public IEnumerable<BaseItem> Sort(IEnumerable<BaseItem> items, User? user, IEnumerable<ItemSortBy> sortBy, SortOrder sortOrder)
        {
            IOrderedEnumerable<BaseItem>? orderedItems = null;

            foreach (var orderBy in sortBy.Select(o => GetComparer(o, user)).Where(c => c is not null))
            {
                if (orderBy is RandomComparer)
                {
                    var randomItems = items.ToArray();
                    Random.Shared.Shuffle(randomItems);
                    items = randomItems;
                    // Items are no longer ordered at this point, so set orderedItems back to null
                    orderedItems = null;
                }
                else if (orderedItems is null)
                {
                    orderedItems = sortOrder == SortOrder.Descending
                        ? items.OrderByDescending(i => i, orderBy)
                        : items.OrderBy(i => i, orderBy);
                }
                else
                {
                    orderedItems = sortOrder == SortOrder.Descending
                        ? orderedItems!.ThenByDescending(i => i, orderBy)
                        : orderedItems!.ThenBy(i => i, orderBy); // orderedItems is set during the first iteration
                }
            }

            return orderedItems ?? items;
        }

        /// <inheritdoc />
        public IEnumerable<BaseItem> Sort(IEnumerable<BaseItem> items, User? user, IEnumerable<(ItemSortBy OrderBy, SortOrder SortOrder)> orderBy)
        {
            IOrderedEnumerable<BaseItem>? orderedItems = null;

            foreach (var (name, sortOrder) in orderBy)
            {
                var comparer = GetComparer(name, user);
                if (comparer is null)
                {
                    continue;
                }

                if (comparer is RandomComparer)
                {
                    var randomItems = items.ToArray();
                    Random.Shared.Shuffle(randomItems);
                    items = randomItems;
                    // Items are no longer ordered at this point, so set orderedItems back to null
                    orderedItems = null;
                }
                else if (orderedItems is null)
                {
                    orderedItems = sortOrder == SortOrder.Descending
                        ? items.OrderByDescending(i => i, comparer)
                        : items.OrderBy(i => i, comparer);
                }
                else
                {
                    orderedItems = sortOrder == SortOrder.Descending
                        ? orderedItems!.ThenByDescending(i => i, comparer)
                        : orderedItems!.ThenBy(i => i, comparer); // orderedItems is set during the first iteration
                }
            }

            return orderedItems ?? items;
        }

        /// <summary>
        /// Gets the comparer.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <param name="user">The user.</param>
        /// <returns>IBaseItemComparer.</returns>
        private IBaseItemComparer? GetComparer(ItemSortBy name, User? user)
        {
            var comparer = Comparers.FirstOrDefault(c => name == c.Type);

            if (comparer is IUserBaseItemComparer)
            {
                if (user is null)
                {
                    throw new ArgumentException($"Sort key '{name}' requires a user, but none was provided.");
                }

                var userComparer = (IUserBaseItemComparer)Activator.CreateInstance(comparer.GetType())!; // only null for Nullable<T> instances

                userComparer.User = user;
                userComparer.UserManager = _userManager;
                userComparer.UserDataManager = _userDataManager;

                return userComparer;
            }

            return comparer;
        }

        /// <inheritdoc />
        public void CreateItem(BaseItem item, BaseItem? parent)
        {
            CreateItems([item], parent, CancellationToken.None);
        }

        /// <inheritdoc />
        public void CreateItems(IReadOnlyList<BaseItem> items, BaseItem? parent, CancellationToken cancellationToken)
        {
            // Resolve and add any local alternate version items that don't exist yet
            // This ensures they exist in the database when LinkedChildren are processed
            var allItems = new List<BaseItem>(items);
            var parentFolder = parent as Folder;
            var parentCollectionType = parent is not null ? GetTopFolderContentType(parent) : null;
            foreach (var item in items)
            {
                // Parental controls filter on the stored score, so it has to match the ratings being saved.
                item.OnMetadataChanged();

                if (item is Video video && video.LocalAlternateVersions.Length > 0)
                {
                    var videoType = video.GetType();
                    foreach (var path in video.LocalAlternateVersions)
                    {
                        if (string.IsNullOrEmpty(path))
                        {
                            continue;
                        }

                        // Use the primary video's type for ID calculation to ensure consistency
                        var altId = GetNewItemId(path, videoType);
                        if (GetItemById(altId) is null && !allItems.Any(i => i.Id.Equals(altId)))
                        {
                            // Alternate version doesn't exist, resolve and create it
                            // ensuring it has the same type as the primary video
                            var altVideo = ResolveAlternateVersion(path, videoType, parentFolder, parentCollectionType);
                            if (altVideo is not null)
                            {
                                altVideo.OwnerId = video.Id;
                                altVideo.SetPrimaryVersionId(video.Id);
                                altVideo.IsInMixedFolder = video.IsInMixedFolder;
                                // ResolveAlternateVersion only sees the alternate's primary file.
                                // If the alternate is itself a stack (e.g. 1080p part1 + part2),
                                // detect its parts from sibling files so its AdditionalParts persist.
                                SetAdditionalPartsFromStack(altVideo, path);
                                allItems.Add(altVideo);
                            }
                        }
                    }
                }
            }

            ResolveItemByNameLinks(allItems);

            _persistenceService.SaveItems(allItems, cancellationToken);

            foreach (var item in allItems)
            {
                RegisterItem(item);
            }

            if (parent is Folder folder)
            {
                folder.Children = null;
                folder.UserData = null;
            }

            if (ItemAdded is not null)
            {
                foreach (var item in items)
                {
                    // With the live tv guide this just creates too much noise
                    if (item.SourceType != SourceType.Library)
                    {
                        continue;
                    }

                    try
                    {
                        ItemAdded(
                            this,
                            new ItemChangeEventArgs
                            {
                                Item = item,
                                Parent = parent ?? item.GetParent()
                            });
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error in ItemAdded event handler");
                    }
                }
            }
        }

        private bool ImageNeedsRefresh(ItemImageInfo image)
        {
            if (image.Path is not null && image.IsLocalFile)
            {
                if (image.Width == 0 || image.Height == 0 || string.IsNullOrEmpty(image.BlurHash))
                {
                    return true;
                }

                try
                {
                    return image.DateModified.Subtract(_fileSystem.GetLastWriteTimeUtc(image.Path)).Duration().TotalSeconds > 1;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Cannot get file info for {0}", image.Path);
                    return false;
                }
            }

            return image.Path is not null && !image.IsLocalFile;
        }

        /// <inheritdoc />
        public async Task UpdateImagesAsync(BaseItem item, bool forceUpdate = false)
        {
            ArgumentNullException.ThrowIfNull(item);

            if (await RefreshImagesAsync(item, forceUpdate).ConfigureAwait(false))
            {
                await _persistenceService.SaveImagesAsync(item).ConfigureAwait(false);
            }

            RegisterItem(item);
        }

        /// <summary>
        /// Refreshes the dimensions, blurhash and modification date of the item's images, without saving them.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="forceUpdate">Whether to refresh every image instead of only the outdated ones.</param>
        /// <returns><c>true</c> if any image was refreshed.</returns>
        private async Task<bool> RefreshImagesAsync(BaseItem item, bool forceUpdate)
        {
            var outdated = forceUpdate
                ? item.ImageInfos.Where(i => i.Path is not null).ToArray()
                : item.ImageInfos.Where(ImageNeedsRefresh).ToArray();

            var parentItem = item.GetParent();
            var isLiveTvShow = item.SourceType != SourceType.Library &&
                               parentItem is not null &&
                               parentItem.SourceType != SourceType.Library; // not a channel

            // Skip image processing if current or live tv show
            if (outdated.Length == 0 || isLiveTvShow)
            {
                return false;
            }

            foreach (var img in outdated)
            {
                var image = img;
                if (!img.IsLocalFile)
                {
                    try
                    {
                        var index = item.GetImageIndex(img);
                        image = await ConvertImageToLocal(item, img, index, true).ConfigureAwait(false);
                    }
                    catch (ArgumentException)
                    {
                        _logger.LogWarning("Cannot get image index for {ImagePath}", img.Path);
                        continue;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or IOException)
                    {
                        _logger.LogWarning(ex, "Cannot fetch image from {ImagePath}", img.Path);
                        continue;
                    }
                    catch (HttpRequestException ex)
                    {
                        _logger.LogWarning(ex, "Cannot fetch image from {ImagePath}. Http status code: {HttpStatus}", img.Path, ex.StatusCode);
                        continue;
                    }
                }

                if (string.IsNullOrEmpty(image.Path) || !File.Exists(image.Path))
                {
                    _logger.LogWarning(
                        "{ImageType} image for {ItemName} ({ItemId}) not found at \"{ImagePath}\", source was {SourcePath}",
                        img.Type,
                        item.Name,
                        item.Id,
                        image.Path,
                        img.Path);
                    continue;
                }

                ImageDimensions size;
                try
                {
                    size = _imageProcessor.GetImageDimensions(item, image);
                    image.Width = size.Width;
                    image.Height = size.Height;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Cannot get image dimensions for {ImagePath}", image.Path);
                    size = default;
                    image.Width = 0;
                    image.Height = 0;
                }

                try
                {
                    var blurhash = _imageProcessor.GetImageBlurHash(image.Path, size);
                    image.BlurHash = blurhash;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Cannot compute blurhash for {ImagePath}", image.Path);
                    image.BlurHash = string.Empty;
                }

                try
                {
                    var modifiedDate = _fileSystem.GetLastWriteTimeUtc(image.Path);
                    image.DateModified = modifiedDate;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Cannot update DateModified for {ImagePath}", image.Path);
                }
            }

            item.ValidateImages();

            return true;
        }

        /// <inheritdoc />
        public async Task UpdateItemsAsync(IReadOnlyList<BaseItem> items, BaseItem parent, ItemUpdateType updateReason, CancellationToken cancellationToken)
        {
            foreach (var item in items)
            {
                // Parental controls filter on the stored score, so it has to match the ratings being saved.
                item.OnMetadataChanged();

                item.DateLastSaved = DateTime.UtcNow;
                if (item.IsFileProtocol)
                {
                    await ProviderManager.SaveMetadataAsync(item, updateReason).ConfigureAwait(false);
                }

                // SaveItems stores the images with the item, so they are only refreshed here. Saving them
                // on their own first fails for an item that has no row yet, such as a cached extra whose
                // owner was deleted and replaced.
                await RefreshImagesAsync(item, updateReason >= ItemUpdateType.ImageUpdate).ConfigureAwait(false);
                RegisterItem(item);

                // Modify again, so saved value is after write time of externally saved metadata
                item.DateLastSaved = DateTime.UtcNow;
            }

            ForgetDroppedLocalAlternateVersions(items);

            // Resolve and add any local alternate version items that don't exist yet
            // This ensures they exist in the database when LinkedChildren are processed
            var allItems = new List<BaseItem>(items);
            var parentFolder = parent as Folder;
            var parentCollectionType = GetTopFolderContentType(parent);
            foreach (var item in items)
            {
                if (item is Video video && video.LocalAlternateVersions.Length > 0)
                {
                    var videoType = video.GetType();
                    foreach (var path in video.LocalAlternateVersions)
                    {
                        if (string.IsNullOrEmpty(path))
                        {
                            continue;
                        }

                        // Use the primary video's type for ID calculation to ensure consistency
                        var altId = GetNewItemId(path, videoType);
                        if (GetItemById(altId) is null && !allItems.Any(i => i.Id.Equals(altId)))
                        {
                            // Alternate version doesn't exist, resolve and create it
                            // ensuring it has the same type as the primary video
                            var altVideo = ResolveAlternateVersion(path, videoType, parentFolder, parentCollectionType);
                            if (altVideo is not null)
                            {
                                altVideo.OwnerId = video.Id;
                                altVideo.SetPrimaryVersionId(video.Id);
                                altVideo.IsInMixedFolder = video.IsInMixedFolder;
                                // ResolveAlternateVersion only sees the alternate's primary file.
                                // If the alternate is itself a stack (e.g. 1080p part1 + part2),
                                // detect its parts from sibling files so its AdditionalParts persist.
                                SetAdditionalPartsFromStack(altVideo, path);
                                allItems.Add(altVideo);
                            }
                        }
                    }
                }
            }

            ResolveItemByNameLinks(allItems);

            // Before the write, because the spelling it replaces is the one still on the row.
            PropagateByNameRenames(allItems);

            _persistenceService.SaveItems(allItems, cancellationToken);

            InvalidateByNameCache(allItems);

            foreach (var item in allItems)
            {
                if (!items.Contains(item))
                {
                    RegisterItem(item);
                }
            }

            if (parent is Folder folder)
            {
                folder.Children = null;
                folder.UserData = null;
            }

            if (ItemUpdated is not null)
            {
                foreach (var item in items)
                {
                    // With the live tv guide this just creates too much noise
                    if (item.SourceType != SourceType.Library)
                    {
                        continue;
                    }

                    try
                    {
                        ItemUpdated(
                            this,
                            new ItemChangeEventArgs
                            {
                                Item = item,
                                Parent = parent,
                                UpdateReason = updateReason
                            });
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error in ItemUpdated event handler");
                    }
                }
            }
        }

        /// <inheritdoc />
        public Task UpdateItemAsync(BaseItem item, BaseItem parent, ItemUpdateType updateReason, CancellationToken cancellationToken)
            => UpdateItemsAsync([item], parent, updateReason, cancellationToken);

        /// <summary>
        /// Forgets the cached local alternate versions of the supplied items that they no longer list.
        /// </summary>
        /// <param name="items">The items about to be saved.</param>
        private void ForgetDroppedLocalAlternateVersions(IReadOnlyList<BaseItem> items)
        {
            foreach (var video in items.OfType<Video>())
            {
                var videoType = video.GetType();
                var keptIds = video.LocalAlternateVersions
                    .Where(path => !string.IsNullOrEmpty(path))
                    .Select(path => GetNewItemId(path, videoType))
                    .ToHashSet();

                foreach (var versionId in GetLocalAlternateVersionIds(video))
                {
                    if (!keptIds.Contains(versionId))
                    {
                        _cache.TryRemove(versionId, out _);
                    }
                }
            }
        }

        /// <inheritdoc />
        public async Task ReattachUserDataAsync(BaseItem item, CancellationToken cancellationToken)
        {
            await _persistenceService.ReattachUserDataAsync(item, cancellationToken).ConfigureAwait(false);
        }

        public async Task RunMetadataSavers(BaseItem item, ItemUpdateType updateReason)
        {
            if (item.IsFileProtocol)
            {
                await ProviderManager.SaveMetadataAsync(item, updateReason).ConfigureAwait(false);
            }

            await UpdateImagesAsync(item, updateReason >= ItemUpdateType.ImageUpdate).ConfigureAwait(false);
        }

        /// <summary>
        /// Reports the item removed.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="parent">The parent item.</param>
        public void ReportItemRemoved(BaseItem item, BaseItem parent)
        {
            if (ItemRemoved is not null)
            {
                try
                {
                    ItemRemoved(
                        this,
                        new ItemChangeEventArgs
                        {
                            Item = item,
                            Parent = parent
                        });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in ItemRemoved event handler");
                }
            }
        }

        /// <summary>
        /// Retrieves the item.
        /// </summary>
        /// <param name="id">The id.</param>
        /// <returns>BaseItem.</returns>
        public BaseItem RetrieveItem(Guid id)
        {
            return _itemRepository.RetrieveItem(id);
        }

        public List<Folder> GetCollectionFolders(BaseItem item)
        {
            return GetCollectionFolders(item, GetUserRootFolder().Children.OfType<Folder>());
        }

        public List<Folder> GetCollectionFolders(BaseItem item, IEnumerable<Folder> allUserRootChildren)
        {
            while (item is not null)
            {
                var parent = item.GetParent();

                if (parent is AggregateFolder)
                {
                    break;
                }

                if (parent is null)
                {
                    var owner = item.GetOwner();

                    if (owner is null)
                    {
                        break;
                    }

                    item = owner;
                }
                else
                {
                    item = parent;
                }
            }

            if (item is null)
            {
                return [];
            }

            return GetCollectionFoldersInternal(item, allUserRootChildren);
        }

        private static List<Folder> GetCollectionFoldersInternal(BaseItem item, IEnumerable<Folder> allUserRootChildren)
        {
            return allUserRootChildren
                .Where(i => string.Equals(i.Path, item.Path, StringComparison.OrdinalIgnoreCase) || i.PhysicalLocations.Contains(item.Path.AsSpan(), StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        public LibraryOptions GetLibraryOptions(BaseItem item)
        {
            if (item is CollectionFolder collectionFolder)
            {
                return collectionFolder.GetLibraryOptions();
            }

            // List.Find is more performant than FirstOrDefault due to enumerator allocation
            return GetCollectionFolders(item)
                .Find(folder => folder is CollectionFolder) is CollectionFolder collectionFolder2
                    ? collectionFolder2.GetLibraryOptions()
                    : new LibraryOptions();
        }

        public CollectionType? GetContentType(BaseItem item)
        {
            var configuredContentType = GetConfiguredContentType(item, false);
            if (configuredContentType is not null)
            {
                return configuredContentType;
            }

            configuredContentType = GetConfiguredContentType(item, true);
            if (configuredContentType is not null)
            {
                return configuredContentType;
            }

            return GetInheritedContentType(item);
        }

        public CollectionType? GetInheritedContentType(BaseItem item)
        {
            var type = GetTopFolderContentType(item);

            if (type is not null)
            {
                return type;
            }

            return item.GetParents()
                .Select(GetConfiguredContentType)
                .LastOrDefault(i => i is not null);
        }

        public CollectionType? GetConfiguredContentType(BaseItem item)
        {
            return GetConfiguredContentType(item, false);
        }

        public CollectionType? GetConfiguredContentType(string path)
        {
            return GetContentTypeOverride(path, false);
        }

        public CollectionType? GetConfiguredContentType(BaseItem item, bool inheritConfiguredPath)
        {
            if (item is ICollectionFolder collectionFolder)
            {
                return collectionFolder.CollectionType;
            }

            return GetContentTypeOverride(item.ContainingFolderPath, inheritConfiguredPath);
        }

        private CollectionType? GetContentTypeOverride(string path, bool inherit)
        {
            var nameValuePair = _configurationManager.Configuration.ContentTypes
                                    .FirstOrDefault(i => _fileSystem.AreEqual(i.Name, path)
                                                         || (inherit && !string.IsNullOrEmpty(i.Name)
                                                                     && _fileSystem.ContainsSubPath(i.Name, path)));
            if (Enum.TryParse<CollectionType>(nameValuePair?.Value, out var collectionType))
            {
                return collectionType;
            }

            return null;
        }

        private CollectionType? GetTopFolderContentType(BaseItem item)
        {
            if (item is null)
            {
                return null;
            }

            while (!item.ParentId.IsEmpty())
            {
                var parent = item.GetParent();
                if (parent is null || parent is AggregateFolder)
                {
                    break;
                }

                item = parent;
            }

            return GetUserRootFolder().Children
                .OfType<ICollectionFolder>()
                .Where(i => string.Equals(i.Path, item.Path, StringComparison.OrdinalIgnoreCase) || i.PhysicalLocations.Contains(item.Path))
                .Select(i => i.CollectionType)
                .FirstOrDefault(i => i is not null);
        }

        public UserView GetNamedView(
            User user,
            string name,
            CollectionType? viewType,
            string sortName)
        {
            return GetNamedView(user, name, Guid.Empty, viewType, sortName);
        }

        public UserView GetNamedView(
            string name,
            CollectionType viewType,
            string sortName)
        {
            var path = Path.Combine(
                _configurationManager.ApplicationPaths.InternalMetadataPath,
                "views",
                _fileSystem.GetValidFilename(viewType.ToString()));

            // The display name is localized, so it must not take part in the id.
            var id = GetNewItemId(path + "_namedview_" + viewType.ToString(), typeof(UserView));

            var item = GetItemById(id) as UserView;

            var refresh = false;

            if (item is null || !string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                var info = Directory.CreateDirectory(path);
                item = new UserView
                {
                    Path = path,
                    Id = id,
                    DateCreated = info.CreationTimeUtc,
                    DateModified = info.LastWriteTimeUtc,
                    Name = name,
                    ViewType = viewType,
                    ForcedSortName = sortName
                };

                CreateItem(item, null);

                refresh = true;
            }
            else if (!string.Equals(item.Name, name, StringComparison.Ordinal))
            {
                item.Name = name;
                item.ForcedSortName = sortName;

                refresh = true;
            }

            if (refresh)
            {
                item.UpdateToRepositoryAsync(ItemUpdateType.MetadataImport, CancellationToken.None).GetAwaiter().GetResult();
                ProviderManager.QueueRefresh(item.Id, new MetadataRefreshOptions(new DirectoryService(_fileSystem)), RefreshPriority.Normal);
            }

            return item;
        }

        public UserView GetNamedView(
            User user,
            string name,
            Guid parentId,
            CollectionType? viewType,
            string sortName)
        {
            var id = GetNamedViewId(user, parentId, viewType);

            var path = Path.Combine(_configurationManager.ApplicationPaths.InternalMetadataPath, "views", id.ToString("N", CultureInfo.InvariantCulture));

            var item = GetItemById(id) as UserView;

            var isNew = false;

            if (item is null)
            {
                var info = Directory.CreateDirectory(path);
                item = new UserView
                {
                    Path = path,
                    Id = id,
                    DateCreated = info.CreationTimeUtc,
                    DateModified = info.LastWriteTimeUtc,
                    Name = name,
                    ViewType = viewType,
                    ForcedSortName = sortName,
                    UserId = user.Id,
                    DisplayParentId = parentId
                };

                CreateItem(item, null);

                isNew = true;
            }
            else if (!string.Equals(item.Name, name, StringComparison.Ordinal))
            {
                item.Name = name;
                item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).GetAwaiter().GetResult();
            }

            var lastRefreshedUtc = item.DateLastRefreshed;
            var refresh = isNew || DateTime.UtcNow - lastRefreshedUtc >= _viewRefreshInterval;

            if (!refresh && !item.DisplayParentId.IsEmpty())
            {
                var displayParent = GetItemById(item.DisplayParentId);
                refresh = displayParent is not null && displayParent.DateLastSaved > lastRefreshedUtc;
            }

            if (refresh)
            {
                ProviderManager.QueueRefresh(
                    item.Id,
                    new MetadataRefreshOptions(new DirectoryService(_fileSystem))
                    {
                        // Need to force save to increment DateLastSaved
                        ForceSave = true
                    },
                    RefreshPriority.Normal);
            }

            return item;
        }

        public Guid GetNamedViewId(User user, Guid parentId, CollectionType? viewType)
        {
            var parentIdString = parentId.IsEmpty()
                ? null
                : parentId.ToString("N", CultureInfo.InvariantCulture);

            // The name is either localized (grouped views) or the library folder's own name.
            var idValues = "38_namedview_" + user.Id.ToString("N", CultureInfo.InvariantCulture) + (parentIdString ?? string.Empty) + (viewType?.ToString() ?? string.Empty);

            return GetNewItemId(idValues, typeof(UserView));
        }

        public UserView GetShadowView(
            BaseItem parent,
            CollectionType? viewType,
            string sortName)
        {
            ArgumentNullException.ThrowIfNull(parent);

            var name = parent.Name;
            var parentId = parent.Id;
            var id = GetShadowViewId(name, parentId, viewType);

            var path = parent.Path;

            var item = GetItemById(id) as UserView;

            var isNew = false;

            if (item is null)
            {
                var info = Directory.CreateDirectory(path);
                item = new UserView
                {
                    Path = path,
                    Id = id,
                    DateCreated = info.CreationTimeUtc,
                    DateModified = info.LastWriteTimeUtc,
                    Name = name,
                    ViewType = viewType,
                    ForcedSortName = sortName,
                    DisplayParentId = parentId
                };

                CreateItem(item, null);

                isNew = true;
            }

            var lastRefreshedUtc = item.DateLastRefreshed;
            var refresh = isNew || DateTime.UtcNow - lastRefreshedUtc >= _viewRefreshInterval;

            if (!refresh && !item.DisplayParentId.IsEmpty())
            {
                var displayParent = GetItemById(item.DisplayParentId);
                refresh = displayParent is not null && displayParent.DateLastSaved > lastRefreshedUtc;
            }

            if (refresh)
            {
                ProviderManager.QueueRefresh(
                    item.Id,
                    new MetadataRefreshOptions(new DirectoryService(_fileSystem))
                    {
                        // Need to force save to increment DateLastSaved
                        ForceSave = true
                    },
                    RefreshPriority.Normal);
            }

            return item;
        }

        public Guid GetShadowViewId(string name, Guid parentId, CollectionType? viewType)
        {
            var idValues = "38_namedview_" + name + parentId + (viewType?.ToString() ?? string.Empty);

            return GetNewItemId(idValues, typeof(UserView));
        }

        public UserView GetNamedView(
            string name,
            Guid parentId,
            CollectionType? viewType,
            string sortName,
            string uniqueId)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);

            var parentIdString = parentId.IsEmpty()
                ? null
                : parentId.ToString("N", CultureInfo.InvariantCulture);
            var idValues = "37_namedview_" + (parentIdString ?? string.Empty) + (viewType?.ToString() ?? string.Empty);
            if (!string.IsNullOrEmpty(uniqueId))
            {
                idValues += uniqueId;
            }

            var id = GetNewItemId(idValues, typeof(UserView));

            var path = Path.Combine(_configurationManager.ApplicationPaths.InternalMetadataPath, "views", id.ToString("N", CultureInfo.InvariantCulture));

            var item = GetItemById(id) as UserView;

            var isNew = false;

            if (item is null)
            {
                var info = Directory.CreateDirectory(path);
                item = new UserView
                {
                    Path = path,
                    Id = id,
                    DateCreated = info.CreationTimeUtc,
                    DateModified = info.LastWriteTimeUtc,
                    Name = name,
                    ViewType = viewType,
                    ForcedSortName = sortName,
                    DisplayParentId = parentId
                };

                CreateItem(item, null);

                isNew = true;
            }

            if (viewType != item.ViewType || !string.Equals(item.Name, name, StringComparison.Ordinal))
            {
                item.ViewType = viewType;
                item.Name = name;
                item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).GetAwaiter().GetResult();
            }

            var lastRefreshedUtc = item.DateLastRefreshed;
            var refresh = isNew || DateTime.UtcNow - lastRefreshedUtc >= _viewRefreshInterval;

            if (!refresh && !item.DisplayParentId.IsEmpty())
            {
                var displayParent = GetItemById(item.DisplayParentId);
                refresh = displayParent is not null && displayParent.DateLastSaved > lastRefreshedUtc;
            }

            if (refresh)
            {
                ProviderManager.QueueRefresh(
                    item.Id,
                    new MetadataRefreshOptions(new DirectoryService(_fileSystem))
                    {
                        // Need to force save to increment DateLastSaved
                        ForceSave = true
                    },
                    RefreshPriority.Normal);
            }

            return item;
        }

        public BaseItem GetParentItem(Guid? parentId, Guid? userId)
        {
            if (parentId.HasValue)
            {
                return GetItemById(parentId.Value) ?? throw new ArgumentException($"Invalid parent id: {parentId.Value}");
            }

            if (!userId.IsNullOrEmpty())
            {
                return GetUserRootFolder();
            }

            return RootFolder;
        }

        /// <inheritdoc />
        public void QueueLibraryScan()
        {
            _taskManager.QueueScheduledTask<RefreshMediaLibraryTask>();
        }

        /// <inheritdoc />
        public int? GetSeasonNumberFromPath(string path, Guid? parentId)
        {
            var parentPath = parentId.HasValue ? GetItemById(parentId.Value)?.ContainingFolderPath : null;
            return SeasonPathParser.Parse(path, parentPath, true, true).SeasonNumber;
        }

        /// <inheritdoc />
        public bool FillMissingEpisodeNumbersFromPath(Episode episode, bool forceRefresh)
        {
            var series = episode.Series;
            bool? isAbsoluteNaming = series is not null && string.Equals(series.DisplayOrder, "absolute", StringComparison.OrdinalIgnoreCase);
            if (!isAbsoluteNaming.Value)
            {
                // In other words, no filter applied
                isAbsoluteNaming = null;
            }

            var resolver = new EpisodeResolver(_namingOptions);

            var isFolder = episode.VideoType == VideoType.BluRay || episode.VideoType == VideoType.Dvd;

            EpisodeInfo? episodeInfo = null;
            if (episode.IsFileProtocol)
            {
                episodeInfo = resolver.Resolve(episode.Path, isFolder, null, null, isAbsoluteNaming);
                // Resolve from parent folder if it's not the Season folder
                var parent = episode.GetParent();
                if (episodeInfo is null && parent.GetType() == typeof(Folder))
                {
                    episodeInfo = resolver.Resolve(parent.Path, true, null, null, isAbsoluteNaming);
                    if (episodeInfo is not null)
                    {
                        // add the container
                        episodeInfo.Container = Path.GetExtension(episode.Path)?.TrimStart('.');
                    }
                }
            }

            var changed = false;
            if (episodeInfo is null)
            {
                return changed;
            }

            if (episodeInfo.IsByDate)
            {
                if (episode.IndexNumber.HasValue)
                {
                    episode.IndexNumber = null;
                    changed = true;
                }

                if (episode.IndexNumberEnd.HasValue)
                {
                    episode.IndexNumberEnd = null;
                    changed = true;
                }

                if (!episode.PremiereDate.HasValue)
                {
                    if (episodeInfo.Year.HasValue && episodeInfo.Month.HasValue && episodeInfo.Day.HasValue)
                    {
                        episode.PremiereDate = new DateTime(episodeInfo.Year.Value, episodeInfo.Month.Value, episodeInfo.Day.Value).ToUniversalTime();
                    }

                    if (episode.PremiereDate.HasValue)
                    {
                        changed = true;
                    }
                }

                if (episode.ProductionYear is null)
                {
                    episode.ProductionYear = episodeInfo.Year;

                    if (episode.ProductionYear is not null)
                    {
                        changed = true;
                    }
                }
            }
            else
            {
                if (!episode.IndexNumber.HasValue || forceRefresh)
                {
                    if (episode.IndexNumber != episodeInfo.EpisodeNumber)
                    {
                        changed = true;
                    }

                    episode.IndexNumber = episodeInfo.EpisodeNumber;
                }

                if (!episode.IndexNumberEnd.HasValue || forceRefresh)
                {
                    if (episode.IndexNumberEnd != episodeInfo.EndingEpisodeNumber)
                    {
                        changed = true;
                    }

                    episode.IndexNumberEnd = episodeInfo.EndingEpisodeNumber;
                }

                if (!episode.ParentIndexNumber.HasValue || forceRefresh)
                {
                    if (episode.ParentIndexNumber != episodeInfo.SeasonNumber)
                    {
                        changed = true;
                    }

                    episode.ParentIndexNumber = episodeInfo.SeasonNumber;
                }
            }

            if (!episode.ParentIndexNumber.HasValue)
            {
                var season = episode.Season;

                if (season is not null)
                {
                    episode.ParentIndexNumber = season.IndexNumber;
                }

                if (episode.ParentIndexNumber.HasValue)
                {
                    changed = true;
                }
            }

            return changed;
        }

        public ItemLookupInfo ParseName(string name)
        {
            var namingOptions = _namingOptions;
            var result = VideoResolver.CleanDateTime(name, namingOptions);

            return new ItemLookupInfo
            {
                Name = VideoResolver.TryCleanString(result.Name, namingOptions, out var newName) ? newName : result.Name,
                Year = result.Year
            };
        }

        public IEnumerable<BaseItem> FindExtras(BaseItem owner, IReadOnlyList<FileSystemMetadata> fileSystemChildren, IDirectoryService directoryService)
        {
            // Apply .ignore rules
            var filtered = fileSystemChildren.Where(c => !_dotIgnoreIgnoreRule.ShouldIgnore(c, owner));
            var isFolder = owner.IsFolder || (owner is Video video && (video.VideoType == VideoType.BluRay || video.VideoType == VideoType.Dvd));
            var ownerVideoInfo = VideoResolver.Resolve(owner.Path, isFolder, _namingOptions, libraryRoot: owner.ContainingFolderPath);
            if (ownerVideoInfo is null)
            {
                return [];
            }

            var candidates = new List<ExtraCandidate>();

            foreach (var current in filtered)
            {
                if (current.IsDirectory && _namingOptions.AllExtrasTypesFolderNames.ContainsKey(current.Name))
                {
                    var filesInSubFolder = _fileSystem.GetFiles(current.FullName, null, false, false);
                    var filesInSubFolderList = filesInSubFolder.ToList();

                    bool subFolderIsMixedFolder = filesInSubFolderList.Count > 1;

                    foreach (var file in filesInSubFolderList)
                    {
                        if (!_extraResolver.TryGetExtraTypeForOwner(file.FullName, ownerVideoInfo, out var extraType, out var extraRule))
                        {
                            continue;
                        }

                        AddCandidate(file, extraType.Value, extraRule, subFolderIsMixedFolder);
                    }
                }
                else if (!current.IsDirectory && _extraResolver.TryGetExtraTypeForOwner(current.FullName, ownerVideoInfo, out var extraType, out var extraRule))
                {
                    AddCandidate(current, extraType.Value, extraRule, false);
                }
            }

            var extras = new List<BaseItem>();
            var typeCounters = new Dictionary<ExtraType, int>();
            var generatedNames = new Dictionary<ExtraType, HashSet<string>>();

            // Order by path so that the numbering handed out below does not depend on the
            // order the file system happened to list the folder in
            foreach (var candidate in candidates.OrderBy(c => c.Extra.Path, StringComparer.Ordinal))
            {
                var extra = PrepareExtra(candidate);
                if (extra is not null)
                {
                    extras.Add(extra);
                }
            }

            return extras;

            void AddCandidate(FileSystemMetadata file, ExtraType extraType, ExtraRule extraRule, bool isInMixedFolder)
            {
                var extra = ResolvePath(_fileSystem.GetFileInfo(file.FullName), directoryService, _extraResolver.GetResolversForExtraType(extraType));
                if (extra is Video or Audio)
                {
                    candidates.Add(new ExtraCandidate(extra, extraType, extraRule, isInMixedFolder));
                }
            }

            BaseItem? PrepareExtra(ExtraCandidate candidate)
            {
                var resolved = candidate.Extra;
                var extra = resolved;
                var name = GetExtraName(candidate, ownerVideoInfo, typeCounters);

                // Try to retrieve it from the db. If we don't find it, use the resolved version
                var itemById = GetItemById(extra.Id);
                if (itemById is not null)
                {
                    extra = itemById;
                }

                // The name derived from the file is only a default. A name that came from anywhere else,
                // such as a local metadata file, is the user's and has to survive the scan, so only a
                // name this method handed out itself is renewed; RefreshExtras persists the change.
                if (!string.IsNullOrEmpty(name)
                    && extra.LockedFields?.Contains(MetadataField.Name) != true
                    && (itemById is null || IsGeneratedExtraName(extra.Name, candidate)))
                {
                    extra.Name = name;
                }

                // Only update extra type if it is more specific then the currently known extra type
                if (extra.ExtraType is null or ExtraType.Unknown || candidate.ExtraType != ExtraType.Unknown)
                {
                    extra.ExtraType = candidate.ExtraType;
                }

                // Only return items that are actual extras (have ExtraType set)
                // Note: OwnerId and ParentId are set by RefreshExtras, not here,
                // so that RefreshExtras can detect when they need updating and set ForceSave.
                if (extra.ExtraType is not null)
                {
                    extra.IsInMixedFolder = candidate.IsInMixedFolder;
                    return extra;
                }

                return null;
            }

            bool IsGeneratedExtraName(string currentName, ExtraCandidate candidate)
            {
                // The file name is what an extra was called before it was given a name of its type
                if (string.Equals(currentName, candidate.Extra.Name, StringComparison.Ordinal))
                {
                    return true;
                }

                if (!generatedNames.TryGetValue(candidate.ExtraType, out var names))
                {
                    // Any of the numbers of this type may have been handed out, as the order the extras
                    // of a type are numbered in shifts as files appear beside them or are taken away
                    names = new HashSet<string>(StringComparer.Ordinal);
                    var count = candidates.Count(c => c.ExtraType == candidate.ExtraType);
                    for (var seen = 0; seen < count; seen++)
                    {
                        names.Add(GetNumberedExtraName(candidate.ExtraType, seen));
                    }

                    generatedNames[candidate.ExtraType] = names;
                }

                return names.Contains(currentName);
            }
        }

        /// <summary>
        /// Gets the name to give an extra.
        /// </summary>
        /// <param name="candidate">The resolved extra.</param>
        /// <param name="ownerVideoInfo">The naming info of the owner.</param>
        /// <param name="typeCounters">Number of extras named after their type so far, per type.</param>
        /// <returns>The name.</returns>
        private string GetExtraName(ExtraCandidate candidate, VideoFileInfo ownerVideoInfo, Dictionary<ExtraType, int> typeCounters)
        {
            var isNamedAfterOwner = candidate.ExtraRule.RuleType switch
            {
                ExtraRuleType.Filename => true,
                ExtraRuleType.Suffix => string.Equals(candidate.Extra.Name, ownerVideoInfo.Name, StringComparison.OrdinalIgnoreCase),
                _ => false
            };

            if (!isNamedAfterOwner)
            {
                return candidate.Extra.Name;
            }

            typeCounters.TryGetValue(candidate.ExtraType, out var seen);
            typeCounters[candidate.ExtraType] = seen + 1;

            return GetNumberedExtraName(candidate.ExtraType, seen);
        }

        /// <summary>
        /// Gets the name given to the n-th extra of a type that is named after its type.
        /// </summary>
        /// <param name="extraType">The extra type.</param>
        /// <param name="seen">Number of extras of the type named before this one.</param>
        /// <returns>The name.</returns>
        private string GetNumberedExtraName(ExtraType extraType, int seen)
        {
            var typeName = _localization.GetServerLocalizedString(GetExtraTypeNameKey(extraType));

            return seen == 0
                ? typeName
                : string.Format(
                    CultureInfo.InvariantCulture,
                    _localization.GetServerLocalizedString("NameExtraNumbered"),
                    typeName,
                    seen + 1);
        }

        private static string GetExtraTypeNameKey(ExtraType extraType) => extraType switch
        {
            ExtraType.Clip => "NameExtraClip",
            ExtraType.Trailer => "NameExtraTrailer",
            ExtraType.BehindTheScenes => "NameExtraBehindTheScenes",
            ExtraType.DeletedScene => "NameExtraDeletedScene",
            ExtraType.Interview => "NameExtraInterview",
            ExtraType.Scene => "NameExtraScene",
            ExtraType.Sample => "NameExtraSample",
            ExtraType.ThemeSong => "NameExtraThemeSong",
            ExtraType.ThemeVideo => "NameExtraThemeVideo",
            ExtraType.Featurette => "NameExtraFeaturette",
            ExtraType.Short => "NameExtraShort",
            _ => "NameExtraUnknown"
        };

        public IReadOnlyList<PersonInfo> GetPeople(InternalPeopleQuery query)
        {
            return _peopleRepository.GetPeople(query).Items;
        }

        public IReadOnlyList<PersonInfo> GetPeople(BaseItem item)
        {
            if (item.SupportsPeople)
            {
                var people = GetPeople(new InternalPeopleQuery
                {
                    ItemId = item.Id
                });

                if (people.Count > 0)
                {
                    return people;
                }
            }

            return [];
        }

        public QueryResult<BaseItem> GetPeopleItems(InternalPeopleQuery query)
        {
            ArgumentNullException.ThrowIfNull(query);

            // This hands back by-name items, so the people without one are not ours to report.
            query.MustHaveItem = true;

            var queryResult = _peopleRepository.GetPeople(query);
            var baseItems = queryResult.Items.Select(i =>
                {
                    try
                    {
                        return i.PersonItemId.IsEmpty() ? null : GetItemById(i.PersonItemId) as Person;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error retrieving the item for person {Name}", i.Name);
                        return null;
                    }
                })
                .Where(i => i is not null)
                .Where(i => query.User is null || i!.IsVisible(query.User))
                .OfType<BaseItem>()
                .ToList()
                .AsReadOnly();

            return new QueryResult<BaseItem>
            {
                StartIndex = queryResult.StartIndex,
                TotalRecordCount = queryResult.TotalRecordCount,
                Items = baseItems,
            };
        }

        public IReadOnlyList<string> GetPeopleNames(InternalPeopleQuery query)
        {
            return _peopleRepository.GetPeopleNames(query);
        }

        /// <inheritdoc/>
        public int DeleteOrphanedCredits()
        {
            return _peopleRepository.DeleteOrphanedCredits();
        }

        /// <inheritdoc/>
        public IReadOnlyDictionary<Guid, IReadOnlyList<string>> GetPeopleNamesByItems(IReadOnlyList<Guid> itemIds, IReadOnlyList<string> personTypes)
        {
            return _peopleRepository.GetPeopleNamesByItems(itemIds, personTypes);
        }

        /// <inheritdoc/>
        public IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>> GetPeopleByItems(IReadOnlyList<Guid> itemIds)
        {
            return _peopleRepository.GetPeopleByItems(itemIds);
        }

        public void UpdatePeople(BaseItem item, List<PersonInfo> people)
        {
            UpdatePeopleAsync(item, people, CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <inheritdoc />
        public async Task UpdatePeopleAsync(BaseItem item, IReadOnlyList<PersonInfo> people, CancellationToken cancellationToken)
        {
            if (!item.SupportsPeople)
            {
                return;
            }

            if (people is not null)
            {
                people = WithArtistCredits(item, people.Where(e => e is not null).ToList());
                UseArtistProviderKeys(people);

                var personEntities = ResolvePeople(item, people);
                _peopleRepository.UpdatePeople(item.Id, people);
                await SavePeopleMetadataAsync(personEntities, people, cancellationToken).ConfigureAwait(false);
            }
        }

        // The artist lists are what the editor, the NFO readers, ffprobe and channels write, and the
        // credits are all a query reads, so every name on them needs a credit of its own, and a credit
        // whose name has left them goes with it.
        private static List<PersonInfo> WithArtistCredits(BaseItem item, List<PersonInfo> people)
        {
            AddArtistCredits(people, (item as IHasAlbumArtist)?.AlbumArtists, PersonKind.AlbumArtist);
            AddArtistCredits(people, (item as IHasArtist)?.Artists, PersonKind.Artist);
            return people;
        }

        private static void AddArtistCredits(List<PersonInfo> people, IReadOnlyList<string>? names, PersonKind kind)
        {
            if (names is null)
            {
                return;
            }

            var listed = names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.GetCleanValue()).ToHashSet(StringComparer.Ordinal);
            people.RemoveAll(p => p.Type == kind && !listed.Contains(p.Name.GetCleanValue()));

            foreach (var name in names)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                // A credit the caller already has keeps its provider ids.
                var cleanName = name.GetCleanValue();
                if (!people.Any(p => p.Type == kind && string.Equals(p.Name.GetCleanValue(), cleanName, StringComparison.Ordinal)))
                {
                    people.Add(new PersonInfo { Name = name.Trim(), Type = kind });
                }
            }
        }

        // An album artist's id names the same MusicBrainz artist as a track artist's, and a MusicArtist
        // only carries the latter key, so under its own key it could never tell two artists apart.
        private static void UseArtistProviderKeys(IReadOnlyList<PersonInfo> people)
        {
            foreach (var person in people)
            {
                if (IsMusicArtistCredit(person.Type)
                    && person.ProviderIds.Remove(nameof(MetadataProvider.MusicBrainzAlbumArtist), out var artistId))
                {
                    person.ProviderIds.TryAdd(nameof(MetadataProvider.MusicBrainzArtist), artistId);
                }
            }
        }

        private Dictionary<Guid, BaseItem> ResolvePeople(BaseItem item, IReadOnlyList<PersonInfo> people)
        {
            // Keyed by kind as well as name: an Artist and a Composer credit resolve to different items.
            // The ids are part of the key, because one name can be two humans on the same release.
            var byCredit = new Dictionary<(string CleanName, bool IsArtist, string Ids, Guid LinkedId), BaseItem>();
            var attempted = new HashSet<(string CleanName, bool IsArtist, string Ids, Guid LinkedId)>();
            var resolved = new Dictionary<Guid, BaseItem>();

            // What this pass knows about an item before SavePeopleMetadataAsync has written it down.
            var claimedIds = new Dictionary<Guid, Dictionary<string, string>>();
            IReadOnlyList<PersonInfo>? existingCredits = null;
            IReadOnlyList<PersonInfo> GetExistingCredits()
                => existingCredits ??= _peopleRepository.GetPeopleByItems([item.Id]).GetValueOrDefault(item.Id) ?? [];

            foreach (var person in people)
            {
                if (string.IsNullOrEmpty(person.Name))
                {
                    continue;
                }

                var isArtist = IsMusicArtistCredit(person.Type);
                var cleanName = person.Name.GetCleanValue();
                var linkedId = GetLinkedPersonItemId(person, cleanName, GetExistingCredits, resolved.ContainsKey);
                var key = (cleanName, isArtist, GetProviderIdSignature(person.ProviderIds), linkedId);
                if (attempted.Add(key))
                {
                    // The id identifies the human, the spelling only how this release wrote it down.
                    var entity = (isArtist ? GetFolderArtist(item, person, cleanName, claimedIds) : null)
                        ?? GetLinkedCreditItem(linkedId, person, isArtist)
                        ?? FindByProviderIds(person, isArtist ? BaseItemKind.MusicArtist : BaseItemKind.Person)
                        ?? GetOrCreateCreditItem(person.Name, person.Type, person.ProviderIds, claimedIds);
                    if (entity is not null)
                    {
                        byCredit[key] = entity;
                        resolved[entity.Id] = entity;
                        ClaimProviderIds(claimedIds, entity.Id, person.ProviderIds);
                    }
                }

                if (byCredit.TryGetValue(key, out var creditEntity))
                {
                    person.PersonItemId = creditEntity.Id;
                }
            }

            return resolved;
        }

        // The person this credit is already linked to, so a save that carries no provider ids (the
        // metadata editor, an NFO) cannot move it off a person those ids resolved it to earlier.
        private static Guid GetLinkedPersonItemId(PersonInfo person, string cleanName, Func<IReadOnlyList<PersonInfo>> getExistingCredits, Func<Guid, bool> isTaken)
        {
            var hasProviderIds = person.ProviderIds.Values.Any(v => !string.IsNullOrWhiteSpace(v));
            if (person.PersonItemId.IsEmpty() && hasProviderIds)
            {
                return Guid.Empty;
            }

            // Only credits of the same side: an Artist links to a MusicArtist, everything else to a Person.
            var isArtist = IsMusicArtistCredit(person.Type);
            var sameName = getExistingCredits()
                .Where(e => !e.PersonItemId.IsEmpty() && IsMusicArtistCredit(e.Type) == isArtist && string.Equals(e.Name.GetCleanValue(), cleanName, StringComparison.Ordinal))
                .ToList();

            // A link the caller carries only counts while the name still matches, or a renamed cast entry keeps the old person.
            if (!person.PersonItemId.IsEmpty())
            {
                return sameName.Any(e => e.PersonItemId.Equals(person.PersonItemId)) ? person.PersonItemId : Guid.Empty;
            }

            var candidates = sameName.Where(e => e.Type == person.Type).ToList();
            if (candidates.Count == 0)
            {
                candidates = sameName;
            }

            // Two humans of one name are told apart by the role each of them plays.
            var role = person.Role?.Trim() ?? string.Empty;
            var sameRole = candidates.Where(e => string.Equals(e.Role ?? string.Empty, role, StringComparison.OrdinalIgnoreCase)).ToList();
            var linkedIds = (sameRole.Count > 0 ? sameRole : candidates).Select(e => e.PersonItemId).Distinct().ToList();

            // Without even that they keep the order they were credited in, one credit each.
            return linkedIds.Count == 1 ? linkedIds[0] : linkedIds.FirstOrDefault(e => !isTaken(e));
        }

        private static void ClaimProviderIds(Dictionary<Guid, Dictionary<string, string>> claimedIds, Guid itemId, IReadOnlyDictionary<string, string> providerIds)
        {
            if (!claimedIds.TryGetValue(itemId, out var claimed))
            {
                claimedIds[itemId] = claimed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            foreach (var (provider, value) in providerIds)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    claimed.TryAdd(provider, value);
                }
            }
        }

        // The provider that says the item is somebody else, from its own ids or those it was given in this pass.
        private static string? FindIdentityConflict(
            BaseItem item,
            IReadOnlyDictionary<string, string> providerIds,
            Dictionary<Guid, Dictionary<string, string>>? claimedIds)
        {
            var conflict = item.FindConflictingProvider(providerIds);
            if (conflict is not null || claimedIds is null || !claimedIds.TryGetValue(item.Id, out var claimed))
            {
                return conflict;
            }

            return new PersonInfo { ProviderIds = claimed }.FindConflictingProvider(providerIds);
        }

        // The artist whose folder holds the item, when the credit names it. The files in the folder are the
        // artist's own, so their tags outrank an id its provider only found by searching for the name.
        private static MusicArtist? GetFolderArtist(
            BaseItem item,
            PersonInfo person,
            string cleanName,
            Dictionary<Guid, Dictionary<string, string>> claimedIds)
        {
            var artist = item.FindParent<MusicArtist>();
            if (artist?.Name is null || !string.Equals(artist.Name.GetCleanValue(), cleanName, StringComparison.Ordinal))
            {
                return null;
            }

            // A second artist of the name on the same release is not the one the folder belongs to.
            return claimedIds.TryGetValue(artist.Id, out var claimed)
                && new PersonInfo { ProviderIds = claimed }.FindConflictingProvider(person.ProviderIds) is not null
                    ? null
                    : artist;
        }

        // Null when the linked item is gone, of the wrong kind, or known under a different provider id.
        private BaseItem? GetLinkedCreditItem(Guid linkedId, PersonInfo person, bool isArtist)
            => !linkedId.IsEmpty()
                && GetItemById(linkedId) is { } linked
                && (linked is MusicArtist) == isArtist
                && linked.FindConflictingProvider(person.ProviderIds) is null
                    ? linked
                    : null;

        private static string GetProviderIdSignature(IReadOnlyDictionary<string, string>? providerIds)
        {
            if (providerIds is null || providerIds.Count == 0)
            {
                return string.Empty;
            }

            return string.Join(
                '|',
                providerIds.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => e.Key + '=' + e.Value));
        }

        // What a second entity of one name is filed under; the by-name types read it back off the path.
        internal static string GetIdentitySuffix(string provider, string value)
        {
            return " [" + provider + "-" + value + "]";
        }

        // All of them, oldest first, because the first may belong to another entity.
        private IReadOnlyList<BaseItem> FindByCleanName(BaseItemKind kind, string name)
        {
            return GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [kind],
                Name = name,
                OrderBy = [(ItemSortBy.DateCreated, SortOrder.Ascending)],
                DtoOptions = new DtoOptions(true)
            });
        }

        // The entity of this name the ids do not rule out, or the suffix to file a new one under when
        // every entity of this name belongs to somebody else. Neither when the ids decide nothing.
        private (BaseItem? Match, string? IdentitySuffix) FindCreditIdentity(
            BaseItemKind kind,
            string name,
            IReadOnlyDictionary<string, string>? providerIds,
            Dictionary<Guid, Dictionary<string, string>>? claimedIds,
            Func<BaseItem, bool> isPreferred)
        {
            if (providerIds is null || providerIds.Count == 0)
            {
                return (null, null);
            }

            string? conflict = null;
            foreach (var entity in FindByCleanName(kind, name).OrderBy(e => isPreferred(e) ? 0 : 1))
            {
                var entityConflict = FindIdentityConflict(entity, providerIds, claimedIds);
                if (entityConflict is null)
                {
                    return (entity, null);
                }

                conflict ??= entityConflict;
            }

            return (null, conflict is null ? null : GetIdentitySuffix(conflict, providerIds[conflict]));
        }

        private static bool IsMusicArtistCredit(PersonKind kind)
            => kind is PersonKind.Artist or PersonKind.AlbumArtist;

        private MusicArtist? GetOrCreateArtist(
            string name,
            IReadOnlyDictionary<string, string>? providerIds,
            Dictionary<Guid, Dictionary<string, string>>? claimedIds)
        {
            try
            {
                var (match, suffix) = FindCreditIdentity(BaseItemKind.MusicArtist, name, providerIds, claimedIds, e => e is MusicArtist { IsAccessedByName: false });
                return match as MusicArtist
                    ?? CreateItemByName<MusicArtist>(MusicArtist.GetPath, name, new DtoOptions(true), suffix);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to get or create artist {Name}", name);
                return null;
            }
        }

        private BaseItem? FindByProviderIds(PersonInfo person, BaseItemKind kind)
        {
            return FindByProviderIds(person.ProviderIds, kind);
        }

        private BaseItem? FindByProviderIds(IReadOnlyDictionary<string, string>? ids, BaseItemKind kind)
        {
            if (ids is null || ids.Count == 0)
            {
                return null;
            }

            var providerIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (provider, value) in ids)
            {
                if (!string.IsNullOrWhiteSpace(provider) && !string.IsNullOrWhiteSpace(value))
                {
                    providerIds[provider] = value;
                }
            }

            if (providerIds.Count == 0)
            {
                return null;
            }

            // Scoped to the kind, because a provider key is not unique across types. Oldest first, so a
            // library holding two entries for one human resolves to a stable one.
            return GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [kind],
                HasAnyProviderId = providerIds,
                OrderBy = [(ItemSortBy.DateCreated, SortOrder.Ascending)],
                Limit = 1,
                DtoOptions = new DtoOptions(true)
            }).FirstOrDefault();
        }

        public async Task<ItemImageInfo> ConvertImageToLocal(BaseItem item, ItemImageInfo image, int imageIndex, bool removeOnFailure)
        {
            HttpRequestException? lastHttpException = null;
            foreach (var url in image.Path.Split('|'))
            {
                try
                {
                    _logger.LogDebug("ConvertImageToLocal item {0} - image url: {1}", item.Id, url);

                    await ProviderManager.SaveImage(item, url, image.Type, imageIndex, CancellationToken.None).ConfigureAwait(false);

                    await item.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, CancellationToken.None).ConfigureAwait(false);

                    var localImage = item.GetImageInfo(image.Type, imageIndex);
                    if (localImage is null)
                    {
                        throw new InvalidOperationException(string.Format(
                            CultureInfo.InvariantCulture,
                            "Downloaded {0} image {1} from {2} is not attached to {3} ({4})",
                            image.Type,
                            imageIndex,
                            url,
                            item.Name,
                            item.Id));
                    }

                    return localImage;
                }
                catch (HttpRequestException ex)
                {
                    if (ex.StatusCode.HasValue
                        && (ex.StatusCode.Value == HttpStatusCode.NotFound || ex.StatusCode.Value == HttpStatusCode.Forbidden))
                    {
                        _logger.LogDebug(ex, "Error downloading image {Url}", url);
                        lastHttpException = ex;
                        continue;
                    }

                    throw;
                }
            }

            if (removeOnFailure)
            {
                // Remove this image to prevent it from retrying over and over
                item.RemoveImage(image);
                await item.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, CancellationToken.None).ConfigureAwait(false);
            }

            // Keep the rejection as the inner exception: callers such as the Live TV guide need the
            // status code to tell a missing image from a provider that is refusing us.
            throw new InvalidOperationException(
                string.Format(
                    CultureInfo.InvariantCulture,
                    "Unable to convert any {0} image url in \"{1}\" to a local file for {2} ({3})",
                    image.Type,
                    image.Path,
                    item.Name,
                    item.Id),
                lastHttpException);
        }

        public async Task AddVirtualFolder(string name, CollectionTypeOptions? collectionType, LibraryOptions options, bool refreshLibrary)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentNullException(nameof(name));
            }

            name = _fileSystem.GetValidFilename(name.Trim());

            var rootFolderPath = _configurationManager.ApplicationPaths.DefaultUserViewsPath;

            var existingNameCount = 1; // first numbered name will be 2
            var virtualFolderPath = Path.Combine(rootFolderPath, name);
            var originalName = name;
            while (Directory.Exists(virtualFolderPath))
            {
                existingNameCount++;
                name = originalName + existingNameCount;
                virtualFolderPath = Path.Combine(rootFolderPath, name);
            }

            var mediaPathInfos = options.PathInfos;
            if (mediaPathInfos is not null)
            {
                var invalidpath = mediaPathInfos.FirstOrDefault(i => !Directory.Exists(i.Path));
                if (invalidpath is not null)
                {
                    throw new ArgumentException("The specified path does not exist: " + invalidpath.Path + ".");
                }
            }

            LibraryMonitor.Stop();

            try
            {
                Directory.CreateDirectory(virtualFolderPath);

                if (collectionType is not null)
                {
                    var path = Path.Combine(virtualFolderPath, collectionType.ToString()!.ToLowerInvariant() + ".collection"); // Can't be null with legal values?

                    FileHelper.CreateEmpty(path);
                }

                CollectionFolder.SaveLibraryOptions(virtualFolderPath, options);

                if (mediaPathInfos is not null)
                {
                    foreach (var path in mediaPathInfos)
                    {
                        AddMediaPathInternal(name, path, false);
                    }
                }

                // The libraries root was listed before this folder existed, so drop that listing:
                // anything still reading it resolves the library set without the new folder.
                _directoryService.Invalidate(virtualFolderPath);
            }
            finally
            {
                await ValidateTopLibraryFolders(CancellationToken.None).ConfigureAwait(false);

                if (refreshLibrary)
                {
                    _ = StartScanInBackground();
                }
                else
                {
                    // Need to add a delay here or directory watchers may still pick up the changes
                    await Task.Delay(1000).ConfigureAwait(false);
                    LibraryMonitor.Start();
                }
            }
        }

        /// <inheritdoc />
        public Person? GetOrCreatePerson(string name)
        {
            return GetOrCreatePerson(name, null, null);
        }

        private Person? GetOrCreatePerson(
            string name,
            IReadOnlyDictionary<string, string>? providerIds,
            Dictionary<Guid, Dictionary<string, string>>? claimedIds)
        {
            var spelledId = GetItemByNameId<Person>(Person.GetPath(name));
            var (match, suffix) = FindCreditIdentity(BaseItemKind.Person, name, providerIds, claimedIds, e => e.Id.Equals(spelledId));
            var personEntity = match as Person ?? (suffix is null ? GetPerson(name) : null);
            if (personEntity is not null)
            {
                return personEntity;
            }

            personEntity = CreatePerson(name, suffix);
            if (personEntity is not null)
            {
                CreateItems([personEntity], null, CancellationToken.None);
            }

            return personEntity;
        }

        /// <inheritdoc />
        public IReadOnlyList<PersonInfo> GetUnlinkedCredits()
        {
            return _peopleRepository.GetUnlinkedCredits();
        }

        /// <inheritdoc />
        public int LinkCreditsToItem(string name, PersonKind kind, Guid itemId)
        {
            return _peopleRepository.LinkCreditsToItem(name, kind, itemId);
        }

        /// <inheritdoc />
        public BaseItem? GetOrCreateCreditItem(string name, PersonKind kind)
        {
            return GetOrCreateCreditItem(name, kind, null, null);
        }

        private BaseItem? GetOrCreateCreditItem(
            string name,
            PersonKind kind,
            IReadOnlyDictionary<string, string>? providerIds,
            Dictionary<Guid, Dictionary<string, string>>? claimedIds)
        {
            return IsMusicArtistCredit(kind)
                ? GetOrCreateArtist(name, providerIds, claimedIds)
                : GetOrCreatePerson(name, providerIds, claimedIds);
        }

        // Null when the person's folder cannot be created.
        private Person? CreatePerson(string name, string? identitySuffix)
        {
            try
            {
                // Into the path only: the name stays what the entity is called, and the id follows the folder.
                var path = Person.GetPath(name + identitySuffix);
                var info = Directory.CreateDirectory(path);
                var personEntity = new Person()
                {
                    Name = name,
                    Id = GetItemByNameId<Person>(path),
                    DateCreated = info.CreationTimeUtc,
                    DateModified = info.LastWriteTimeUtc,
                    Path = path
                };

                personEntity.PresentationUniqueKey = personEntity.CreatePresentationUniqueKey();
                return personEntity;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to create person {Name}", name);
                return null;
            }
        }

        private async Task SavePeopleMetadataAsync(
            IReadOnlyDictionary<Guid, BaseItem> personEntities,
            IReadOnlyList<PersonInfo> people,
            CancellationToken cancellationToken)
        {
            // One person can hold several credits on the same item.
            foreach (var credits in people.GroupBy(e => e.PersonItemId))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!personEntities.TryGetValue(credits.Key, out var personEntity))
                {
                    continue;
                }

                var itemUpdateType = ItemUpdateType.MetadataDownload;
                var saveEntity = false;

                foreach (var person in credits)
                {
                    foreach (var id in person.ProviderIds)
                    {
                        // An id on a locked item was put there by somebody, so it is only ever completed.
                        var known = personEntity.GetProviderId(id.Key);
                        if (!string.Equals(known, id.Value, StringComparison.OrdinalIgnoreCase)
                            && (!personEntity.IsLocked || string.IsNullOrEmpty(known)))
                        {
                            personEntity.SetProviderId(id.Key, id.Value);
                            saveEntity = true;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(person.ImageUrl) && !personEntity.HasImage(ImageType.Primary))
                    {
                        personEntity.SetImage(
                            new ItemImageInfo
                            {
                                Path = person.ImageUrl,
                                Type = ImageType.Primary
                            },
                            0);

                        saveEntity = true;
                        itemUpdateType = ItemUpdateType.ImageUpdate;
                    }
                }

                if (saveEntity)
                {
                    await RunMetadataSavers(personEntity, itemUpdateType).ConfigureAwait(false);
                    personEntity.DateLastSaved = DateTime.UtcNow;

                    CreateItems([personEntity], null, CancellationToken.None);
                }
            }
        }

        internal Task StartScanInBackground()
        {
            // An active scan already handles library structure changes, so this request can be dropped.
            if (IsScanRunning)
            {
                return Task.CompletedTask;
            }

            // Queue instead of restarting so a scan that starts after the check is allowed to finish.
            return Task.Run(QueueLibraryScan);
        }

        public void AddMediaPath(string virtualFolderName, MediaPathInfo mediaPath)
        {
            AddMediaPathInternal(virtualFolderName, mediaPath, true);
        }

        private void AddMediaPathInternal(string virtualFolderName, MediaPathInfo pathInfo, bool saveLibraryOptions)
        {
            ArgumentNullException.ThrowIfNull(pathInfo);

            var path = pathInfo.Path;

            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException(nameof(path));
            }

            if (!Directory.Exists(path))
            {
                throw new FileNotFoundException("The path does not exist.");
            }

            var rootFolderPath = _configurationManager.ApplicationPaths.DefaultUserViewsPath;
            var virtualFolderPath = FileSystemHelper.GetChildPath(rootFolderPath, virtualFolderName)
                ?? throw new FileNotFoundException(
                    string.Format(CultureInfo.InvariantCulture, "The media collection {0} does not exist", virtualFolderName));

            CreateShortcut(virtualFolderPath, pathInfo);

            if (saveLibraryOptions)
            {
                var libraryOptions = CollectionFolder.GetLibraryOptions(virtualFolderPath);

                libraryOptions.PathInfos = [.. libraryOptions.PathInfos, pathInfo];

                SyncLibraryOptionsToLocations(virtualFolderPath, libraryOptions);

                CollectionFolder.SaveLibraryOptions(virtualFolderPath, libraryOptions);
            }
        }

        public void UpdateMediaPath(string virtualFolderName, MediaPathInfo mediaPath)
        {
            ArgumentNullException.ThrowIfNull(mediaPath);

            var rootFolderPath = _configurationManager.ApplicationPaths.DefaultUserViewsPath;
            var virtualFolderPath = FileSystemHelper.GetChildPath(rootFolderPath, virtualFolderName)
                ?? throw new FileNotFoundException(
                    string.Format(CultureInfo.InvariantCulture, "The media collection {0} does not exist", virtualFolderName));

            var libraryOptions = CollectionFolder.GetLibraryOptions(virtualFolderPath);

            SyncLibraryOptionsToLocations(virtualFolderPath, libraryOptions);

            CollectionFolder.SaveLibraryOptions(virtualFolderPath, libraryOptions);
        }

        private void SyncLibraryOptionsToLocations(string virtualFolderPath, LibraryOptions options)
        {
            var topLibraryFolders = GetUserRootFolder().Children.ToList();
            var info = GetVirtualFolderInfo(virtualFolderPath, topLibraryFolders, null);

            if (info.Locations.Length > 0 && info.Locations.Length != options.PathInfos.Length)
            {
                var list = options.PathInfos.ToList();

                foreach (var location in info.Locations)
                {
                    if (!list.Any(i => string.Equals(i.Path, location, StringComparison.Ordinal)))
                    {
                        list.Add(new MediaPathInfo(location));
                    }
                }

                options.PathInfos = list.ToArray();
            }
        }

        public async Task RemoveVirtualFolder(string name, bool refreshLibrary)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentNullException(nameof(name));
            }

            var rootFolderPath = _configurationManager.ApplicationPaths.DefaultUserViewsPath;

            var path = FileSystemHelper.GetChildPath(rootFolderPath, name);

            if (path is null || !Directory.Exists(path))
            {
                throw new FileNotFoundException("The media folder does not exist");
            }

            LibraryMonitor.Stop();

            try
            {
                Directory.Delete(path, true);
                _directoryService.Invalidate(path);
            }
            finally
            {
                CollectionFolder.OnCollectionFolderChange();

                if (refreshLibrary)
                {
                    await ValidateTopLibraryFolders(CancellationToken.None, true).ConfigureAwait(false);

                    _ = StartScanInBackground();
                }
                else
                {
                    // Need to add a delay here or directory watchers may still pick up the changes
                    await Task.Delay(1000).ConfigureAwait(false);
                    LibraryMonitor.Start();
                }
            }
        }

        private void RemoveContentTypeOverrides(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentNullException(nameof(path));
            }

            List<NameValuePair>? removeList = null;

            foreach (var contentType in _configurationManager.Configuration.ContentTypes)
            {
                if (string.IsNullOrWhiteSpace(contentType.Name)
                    || _fileSystem.AreEqual(path, contentType.Name)
                    || _fileSystem.ContainsSubPath(path, contentType.Name))
                {
                    (removeList ??= new()).Add(contentType);
                }
            }

            if (removeList is not null)
            {
                _configurationManager.Configuration.ContentTypes = _configurationManager.Configuration.ContentTypes
                    .Except(removeList)
                    .ToArray();

                _configurationManager.SaveConfiguration();
            }
        }

        public void RemoveMediaPath(string virtualFolderName, string mediaPath)
        {
            ArgumentException.ThrowIfNullOrEmpty(mediaPath);

            var rootFolderPath = _configurationManager.ApplicationPaths.DefaultUserViewsPath;
            var virtualFolderPath = FileSystemHelper.GetChildPath(rootFolderPath, virtualFolderName);

            if (virtualFolderPath is null || !Directory.Exists(virtualFolderPath))
            {
                throw new FileNotFoundException(
                    string.Format(CultureInfo.InvariantCulture, "The media collection {0} does not exist", virtualFolderName));
            }

            var shortcut = _fileSystem.GetFilePaths(virtualFolderPath, true)
                .Where(i => Path.GetExtension(i.AsSpan()).Equals(ShortcutFileExtension, StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault(f => _appHost.ExpandVirtualPath(_fileSystem.ResolveShortcut(f)).Equals(mediaPath, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrEmpty(shortcut))
            {
                _fileSystem.DeleteFile(shortcut);
                _directoryService.Invalidate(shortcut);
            }

            var libraryOptions = CollectionFolder.GetLibraryOptions(virtualFolderPath);

            libraryOptions.PathInfos = libraryOptions
                .PathInfos
                .Where(i => !string.Equals(i.Path, mediaPath, StringComparison.Ordinal))
                .ToArray();

            CollectionFolder.SaveLibraryOptions(virtualFolderPath, libraryOptions);
        }

        private static bool ItemIsVisible(BaseItem? item, User? user)
        {
            if (item is null)
            {
                return false;
            }

            if (user is null)
            {
                return true;
            }

            return item is UserRootFolder || item.IsVisibleStandalone(user);
        }

        public void CreateShortcut(string virtualFolderPath, MediaPathInfo pathInfo)
        {
            var path = pathInfo.Path;
            var rootFolderPath = _configurationManager.ApplicationPaths.DefaultUserViewsPath;

            var shortcutFilename = Path.GetFileNameWithoutExtension(path);

            var lnk = Path.Combine(virtualFolderPath, shortcutFilename + ShortcutFileExtension);

            while (File.Exists(lnk))
            {
                shortcutFilename += "1";
                lnk = Path.Combine(virtualFolderPath, shortcutFilename + ShortcutFileExtension);
            }

            _fileSystem.CreateShortcut(lnk, _appHost.ReverseVirtualPath(path));
            _directoryService.Invalidate(lnk);
            RemoveContentTypeOverrides(path);
        }

        /// <inheritdoc />
        public async Task RerouteLinkedChildReferencesAsync(Guid fromChildId, Guid toChildId)
        {
            var affectedParentIds = _linkedChildrenService.RerouteLinkedChildren(fromChildId, toChildId);

            // Update in-memory LinkedChildren and re-save metadata (NFO) for affected parents
            foreach (var parentId in affectedParentIds)
            {
                if (GetItemById(parentId) is Folder parent)
                {
                    foreach (var lc in parent.LinkedChildren)
                    {
                        if (lc.ItemId.HasValue && lc.ItemId.Value.Equals(fromChildId))
                        {
                            lc.ItemId = toChildId;
                        }
                    }

                    await RunMetadataSavers(parent, ItemUpdateType.MetadataEdit).ConfigureAwait(false);
                }
            }
        }

        /// <inheritdoc />
        public QueryFiltersLegacy GetQueryFiltersLegacy(InternalItemsQuery query)
        {
            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            SetTopParentOrAncestorIds(query);
            return _itemRepository.GetQueryFiltersLegacy(query);
        }

        /// <inheritdoc />
        public IReadOnlyList<int> GetYears(InternalItemsQuery query)
        {
            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            SetTopParentOrAncestorIds(query);
            return _itemRepository.GetYears(query);
        }

        /// <inheritdoc />
        public IReadOnlyList<string> GetOfficialRatings(InternalItemsQuery query)
        {
            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            SetTopParentOrAncestorIds(query);
            return _itemRepository.GetOfficialRatings(query);
        }

        /// <inheritdoc />
        public IReadOnlyList<string> GetTagNames(InternalItemsQuery query)
        {
            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            SetTopParentOrAncestorIds(query);
            return _itemRepository.GetTagNames(query);
        }

        /// <inheritdoc />
        public IReadOnlyList<string> GetMediaStreamLanguages(MediaStreamType mediaStreamType)
        {
            return _mediaStreamRepository.GetMediaStreamLanguages(mediaStreamType);
        }

        /// <inheritdoc />
        public IReadOnlyList<string> GetMediaStreamLanguages(MediaStreamType mediaStreamType, InternalItemsQuery query)
        {
            if (query.User is not null)
            {
                AddUserToQuery(query, query.User);
            }

            SetTopParentOrAncestorIds(query);
            return _itemRepository.GetMediaStreamLanguages(query, mediaStreamType);
        }

        private sealed record ExtraCandidate(BaseItem Extra, ExtraType ExtraType, ExtraRule ExtraRule, bool IsInMixedFolder);
    }
}
