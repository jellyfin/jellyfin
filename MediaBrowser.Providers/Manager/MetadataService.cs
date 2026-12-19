#nullable disable

#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Manager
{
    public abstract class MetadataService<TItemType, TIdType> : IMetadataService
        where TItemType : BaseItem, IHasLookupInfo<TIdType>, new()
        where TIdType : ItemLookupInfo, new()
    {
        private readonly ServiceMerger _merger;

        protected MetadataService(
            IServerConfigurationManager serverConfigurationManager,
            ILogger<MetadataService<TItemType, TIdType>> logger,
            IProviderManager providerManager,
            IFileSystem fileSystem,
            ILibraryManager libraryManager,
            IExternalDataManager externalDataManager,
            IItemRepository itemRepository)
        {
            ServerConfigurationManager = serverConfigurationManager;
            Logger = logger;
            ProviderManager = providerManager;
            FileSystem = fileSystem;
            LibraryManager = libraryManager;
            ExternalDataManager = externalDataManager;
            ItemRepository = itemRepository;
            ImageProvider = new ItemImageProvider(Logger, ProviderManager, FileSystem);
            _merger = new ServiceMerger(this);
        }

        protected ItemImageProvider ImageProvider { get; }

        protected IServerConfigurationManager ServerConfigurationManager { get; }

        protected ILogger<MetadataService<TItemType, TIdType>> Logger { get; }

        protected IProviderManager ProviderManager { get; }

        protected IFileSystem FileSystem { get; }

        protected ILibraryManager LibraryManager { get; }

        protected IExternalDataManager ExternalDataManager { get; }

        protected IItemRepository ItemRepository { get; }

        protected virtual bool EnableUpdatingPremiereDateFromChildren => false;

        protected virtual bool EnableUpdatingGenresFromChildren => false;

        protected virtual bool EnableUpdatingStudiosFromChildren => false;

        protected virtual bool EnableUpdatingOfficialRatingFromChildren => false;

        public virtual int Order => 0;

        private FileSystemMetadata TryGetFileSystemMetadata(string path, IDirectoryService directoryService)
        {
            try
            {
                return directoryService.GetFileSystemEntry(path);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Error getting file {Path}", path);
                return null;
            }
        }

        public virtual async Task<ItemUpdateType> RefreshMetadata(BaseItem item, MetadataRefreshOptions refreshOptions, CancellationToken cancellationToken)
        {
            var itemOfType = (TItemType)item;
            var updateType = ItemUpdateType.None;

            var libraryOptions = LibraryManager.GetLibraryOptions(item);
            var isFirstRefresh = item.DateLastRefreshed == DateTime.MinValue;
            var hasRefreshedMetadata = true;
            var hasRefreshedImages = true;

            var requiresRefresh = libraryOptions.AutomaticRefreshIntervalDays > 0 && (DateTime.UtcNow - item.DateLastRefreshed).TotalDays >= libraryOptions.AutomaticRefreshIntervalDays;

            if (!requiresRefresh && refreshOptions.MetadataRefreshMode != MetadataRefreshMode.None)
            {
                // TODO: If this returns true, should we instead just change metadata refresh mode to Full?
                requiresRefresh = item.RequiresRefresh();

                if (requiresRefresh)
                {
                    Logger.LogDebug("Refreshing {Type} {Item} because item.RequiresRefresh() returned true", typeof(TItemType).Name, item.Path ?? item.Name);
                }
            }

            if (refreshOptions.RemoveOldMetadata && refreshOptions.ReplaceAllImages)
            {
                if (ImageProvider.RemoveImages(item))
                {
                    updateType |= ItemUpdateType.ImageUpdate;
                }
            }

            var localImagesFailed = false;
            var allImageProviders = ProviderManager.GetImageProviders(item, refreshOptions).ToList();

            // Only validate already registered images if we are replacing and saving locally
            if (item.IsSaveLocalMetadataEnabled() && refreshOptions.ReplaceAllImages)
            {
                item.ValidateImages();
            }
            else
            {
                // Run full image validation and register new local images
                try
                {
                    if (ImageProvider.ValidateImages(item, allImageProviders.OfType<ILocalImageProvider>(), refreshOptions))
                    {
                        updateType |= ItemUpdateType.ImageUpdate;
                    }
                }
                catch (Exception ex)
                {
                    localImagesFailed = true;
                    Logger.LogError(ex, "Error validating images for {Item}", item.Path ?? item.Name ?? "Unknown name");
                }
            }

            var metadataResult = new MetadataResult<TItemType>
            {
                Item = itemOfType
            };

            var beforeSaveResult = await BeforeSave(itemOfType, isFirstRefresh || refreshOptions.ReplaceAllMetadata || refreshOptions.MetadataRefreshMode == MetadataRefreshMode.FullRefresh || requiresRefresh || refreshOptions.ForceSave, updateType)
                .ConfigureAwait(false);
            updateType |= beforeSaveResult;

            if (isFirstRefresh)
            {
                await SaveItemAsync(metadataResult, ItemUpdateType.MetadataImport, false, cancellationToken).ConfigureAwait(false);
            }

            // Next run metadata providers
            if (refreshOptions.MetadataRefreshMode != MetadataRefreshMode.None)
            {
                var providers = GetProviders(item, libraryOptions, refreshOptions, isFirstRefresh, requiresRefresh)
                    .ToList();

                if (providers.Count > 0 || isFirstRefresh || requiresRefresh)
                {
                    if (item.BeforeMetadataRefresh(refreshOptions.ReplaceAllMetadata))
                    {
                        updateType |= ItemUpdateType.MetadataImport;
                    }
                }

                if (providers.Count > 0)
                {
                    var id = itemOfType.GetLookupInfo();

                    if (refreshOptions.SearchResult is not null)
                    {
                        ApplySearchResult(id, refreshOptions.SearchResult);
                    }

                    id.IsAutomated = refreshOptions.IsAutomated;

                    var hasMetadataSavers = ProviderManager.GetMetadataSavers(item, libraryOptions).Any();
                    var result = await RefreshWithProviders(metadataResult, id, refreshOptions, providers, ImageProvider, hasMetadataSavers, cancellationToken).ConfigureAwait(false);

                    updateType |= result.UpdateType;
                    if (result.Failures > 0)
                    {
                        hasRefreshedMetadata = false;
                    }
                }
            }

            if (localImagesFailed)
            {
                hasRefreshedImages = false;
            }
            else if (refreshOptions.ImageRefreshMode > MetadataRefreshMode.ValidationOnly)
            {
                // Next run remote image providers, now that local image providers didn't throw
                var providers = GetNonLocalImageProviders(item, allImageProviders, refreshOptions).ToList();

                if (providers.Count > 0)
                {
                    var result = await ImageProvider.RefreshImages(itemOfType, libraryOptions, providers, refreshOptions, cancellationToken).ConfigureAwait(false);

                    updateType |= result.UpdateType;
                    if (result.Failures > 0)
                    {
                        hasRefreshedImages = false;
                    }
                }
            }

            var attemptedFetch = refreshOptions.MetadataRefreshMode > MetadataRefreshMode.ValidationOnly
                || refreshOptions.ImageRefreshMode > MetadataRefreshMode.ValidationOnly;

            var refreshStampNeedsSaving = false;

            if (hasRefreshedMetadata && hasRefreshedImages && attemptedFetch)
            {
                item.DateLastRefreshed = DateTime.UtcNow;
                updateType |= item.OnMetadataChanged();

                // A full refresh queries every provider whether or not anything looks stale. When they all
                // come back empty the stamp is the only thing that changed, and without it nothing records
                // that the lookup happened, so the next pass repeats the same fruitless queries forever.
                refreshStampNeedsSaving = refreshOptions.MetadataRefreshMode == MetadataRefreshMode.FullRefresh
                    || refreshOptions.ImageRefreshMode == MetadataRefreshMode.FullRefresh;
            }

            updateType = await SaveInternal(item, refreshOptions, updateType, isFirstRefresh, requiresRefresh, refreshStampNeedsSaving, metadataResult, cancellationToken).ConfigureAwait(false);

            await AfterMetadataRefresh(itemOfType, refreshOptions, cancellationToken).ConfigureAwait(false);

            return updateType;

            async Task<ItemUpdateType> SaveInternal(BaseItem item, MetadataRefreshOptions refreshOptions, ItemUpdateType updateType, bool isFirstRefresh, bool requiresRefresh, bool refreshStampNeedsSaving, MetadataResult<TItemType> metadataResult, CancellationToken cancellationToken)
            {
                // Save if changes were made, or it's never been saved before
                if (refreshOptions.ForceSave || updateType > ItemUpdateType.None || isFirstRefresh || refreshOptions.ReplaceAllMetadata || requiresRefresh || refreshStampNeedsSaving)
                {
                    if (item.IsFileProtocol)
                    {
                        var file = TryGetFileSystemMetadata(item.Path, refreshOptions.DirectoryService);
                        if (file is not null)
                        {
                            item.DateModified = file.LastWriteTimeUtc;

                            if (!file.IsDirectory)
                            {
                                item.Size = file.Length;
                            }
                        }
                    }

                    // If any of these properties are set then make sure the updateType is not None, just to force everything to save
                    if (refreshOptions.ForceSave || refreshOptions.ReplaceAllMetadata)
                    {
                        updateType |= ItemUpdateType.MetadataDownload;
                    }

                    // Save to database
                    await SaveItemAsync(metadataResult, updateType, isFirstRefresh, cancellationToken).ConfigureAwait(false);
                }

                return updateType;
            }
        }

        private void ApplySearchResult(ItemLookupInfo lookupInfo, RemoteSearchResult result)
        {
            // Episode and Season do not support Identify, so the search results are the Series'
            switch (lookupInfo)
            {
                case EpisodeInfo episodeInfo:
                    episodeInfo.SeriesProviderIds = GetValidProviderIds(result.ProviderIds);
                    episodeInfo.ProviderIds.Clear();
                    break;
                case SeasonInfo seasonInfo:
                    seasonInfo.SeriesProviderIds = GetValidProviderIds(result.ProviderIds);
                    seasonInfo.ProviderIds.Clear();
                    break;
                default:
                    lookupInfo.SetProviderIds(result.ProviderIds);
                    lookupInfo.Name = result.Name;
                    lookupInfo.Year = result.ProductionYear;
                    break;
            }
        }

        private static Dictionary<string, string> GetValidProviderIds(IReadOnlyDictionary<string, string> providerIds)
        {
            var validProviderIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (providerIds is null)
            {
                return validProviderIds;
            }

            foreach (var (name, value) in providerIds)
            {
                if (ProviderIdsExtensions.IsValidProviderId(name, value))
                {
                    validProviderIds[name] = value;
                }
            }

            return validProviderIds;
        }

        protected async Task SaveItemAsync(MetadataResult<TItemType> result, ItemUpdateType reason, bool reattachUserData, CancellationToken cancellationToken)
        {
            await result.Item.UpdateToRepositoryAsync(reason, cancellationToken).ConfigureAwait(false);
            if (reattachUserData)
            {
                await result.Item.ReattachUserDataAsync(cancellationToken).ConfigureAwait(false);
            }

            if (result.Item.SupportsPeople && result.People is not null)
            {
                var baseItem = result.Item;

                await LibraryManager.UpdatePeopleAsync(baseItem, result.People, cancellationToken).ConfigureAwait(false);
            }
        }

        protected virtual Task AfterMetadataRefresh(TItemType item, MetadataRefreshOptions refreshOptions, CancellationToken cancellationToken)
        {
            item.AfterMetadataRefresh();
            return Task.CompletedTask;
        }

        /// <summary>
        /// Before the save.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="isFullRefresh">if set to <c>true</c> [is full refresh].</param>
        /// <param name="currentUpdateType">Type of the current update.</param>
        /// <returns>ItemUpdateType.</returns>
        private async Task<ItemUpdateType> BeforeSave(TItemType item, bool isFullRefresh, ItemUpdateType currentUpdateType)
        {
            var updateType = BeforeSaveInternal(item, isFullRefresh, currentUpdateType);

            updateType |= item.OnMetadataChanged();

            if (updateType == ItemUpdateType.None)
            {
                if (!await ItemRepository.ItemExistsAsync(item.Id).ConfigureAwait(false))
                {
                    return ItemUpdateType.MetadataImport;
                }
            }

            return updateType;
        }

        protected virtual ItemUpdateType BeforeSaveInternal(TItemType item, bool isFullRefresh, ItemUpdateType updateType)
        {
            if (EnableUpdateMetadataFromChildren(item, isFullRefresh, updateType))
            {
                var children = GetChildrenForMetadataUpdates(item);
                updateType = UpdateMetadataFromChildren(item, children, isFullRefresh, updateType);
            }

            var presentationUniqueKey = item.CreatePresentationUniqueKey();
            if (!string.Equals(item.PresentationUniqueKey, presentationUniqueKey, StringComparison.Ordinal))
            {
                item.PresentationUniqueKey = presentationUniqueKey;
                updateType |= ItemUpdateType.MetadataImport;
            }

            // Cleanup extracted files if source file was modified
            var itemPath = item.Path;
            if (!string.IsNullOrEmpty(itemPath))
            {
                var info = FileSystem.GetFileSystemInfo(itemPath);
                if (info.Exists && item.HasChanged(info.LastWriteTimeUtc))
                {
                    Logger.LogDebug("File modification time changed from {Then} to {Now}: {Path}", item.DateModified, info.LastWriteTimeUtc, itemPath);

                    item.DateModified = info.LastWriteTimeUtc;
                    if (ServerConfigurationManager.GetMetadataConfiguration().UseFileCreationTimeForDateAdded)
                    {
                        if (info.CreationTimeUtc > DateTime.MinValue)
                        {
                            item.DateCreated = info.CreationTimeUtc;
                        }
                    }

                    if (item is Video video)
                    {
                        Logger.LogInformation("File changed, pruning extracted data: {Path}", item.Path);
                        ExternalDataManager.DeleteExternalItemDataAsync(video, CancellationToken.None).GetAwaiter().GetResult();
                    }

                    updateType |= ItemUpdateType.MetadataImport;
                }
            }

            return updateType;
        }

        protected virtual bool EnableUpdateMetadataFromChildren(TItemType item, bool isFullRefresh, ItemUpdateType currentUpdateType)
        {
            if (item is Folder folder)
            {
                if (!isFullRefresh && currentUpdateType == ItemUpdateType.None)
                {
                    return folder.SupportsDateLastMediaAdded;
                }

                if (isFullRefresh || currentUpdateType > ItemUpdateType.None)
                {
                    if (EnableUpdatingPremiereDateFromChildren || EnableUpdatingGenresFromChildren || EnableUpdatingStudiosFromChildren || EnableUpdatingOfficialRatingFromChildren)
                    {
                        return true;
                    }

                    if (folder.SupportsDateLastMediaAdded || folder.SupportsCumulativeRunTimeTicks)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        protected virtual IReadOnlyList<BaseItem> GetChildrenForMetadataUpdates(TItemType item)
        {
            if (item is Folder folder)
            {
                return folder.GetRecursiveChildren();
            }

            return [];
        }

        protected virtual ItemUpdateType UpdateMetadataFromChildren(TItemType item, IReadOnlyList<BaseItem> children, bool isFullRefresh, ItemUpdateType currentUpdateType)
        {
            var updateType = ItemUpdateType.None;

            if (item is Folder folder)
            {
                if (folder.SupportsDateLastMediaAdded)
                {
                    updateType |= ChildMetadata.UpdateDateLastMediaAdded(folder, children);
                }

                if ((isFullRefresh || currentUpdateType > ItemUpdateType.None) && folder.SupportsCumulativeRunTimeTicks)
                {
                    updateType |= ChildMetadata.UpdateCumulativeRunTimeTicks(folder, children);
                }
            }

            if (!(isFullRefresh || currentUpdateType > ItemUpdateType.None) || item.IsLocked)
            {
                return updateType;
            }

            if (EnableUpdatingPremiereDateFromChildren)
            {
                updateType |= ChildMetadata.UpdatePremiereDate(item, children);
            }

            if (EnableUpdatingGenresFromChildren)
            {
                updateType |= ChildMetadata.UpdateGenres(item, children);
            }

            if (EnableUpdatingStudiosFromChildren)
            {
                updateType |= ChildMetadata.UpdateStudios(item, children);
            }

            if (EnableUpdatingOfficialRatingFromChildren)
            {
                updateType |= ChildMetadata.UpdateOfficialRating(item, children);
            }

            return updateType;
        }

        /// <summary>
        /// Gets the providers.
        /// </summary>
        /// <param name="item">A media item.</param>
        /// <param name="libraryOptions">The LibraryOptions to use.</param>
        /// <param name="options">The MetadataRefreshOptions to use.</param>
        /// <param name="isFirstRefresh">Specifies first refresh mode.</param>
        /// <param name="requiresRefresh">Specifies refresh mode.</param>
        /// <returns>IEnumerable{`0}.</returns>
        protected IEnumerable<IMetadataProvider> GetProviders(BaseItem item, LibraryOptions libraryOptions, MetadataRefreshOptions options, bool isFirstRefresh, bool requiresRefresh)
        {
            return _merger.SelectProviders(item, ProviderManager.GetMetadataProviders<TItemType>(item, libraryOptions), options, isFirstRefresh, requiresRefresh);
        }

        protected virtual IEnumerable<IImageProvider> GetNonLocalImageProviders(BaseItem item, IEnumerable<IImageProvider> allImageProviders, MetadataRefreshOptions options)
        {
            // Get providers to refresh
            var providers = allImageProviders.Where(i => i is not ILocalImageProvider);

            // When identifying, run the provider the user picked first so the correct image is used.
            if (!string.IsNullOrEmpty(options.SearchResult?.SearchProviderName))
            {
                providers = providers
                    .OrderBy(i => string.Equals(i.Name, options.SearchResult.SearchProviderName, StringComparison.OrdinalIgnoreCase) ? 0 : 1);
            }

            var dateLastImageRefresh = item.DateLastRefreshed;

            // Run all if either of these flags are true
            var runAllProviders = options.ImageRefreshMode == MetadataRefreshMode.FullRefresh || dateLastImageRefresh.Date == DateTime.MinValue.Date;

            if (!runAllProviders)
            {
                providers = providers
                    .Where(i =>
                    {
                        if (i is IHasItemChangeMonitor hasFileChangeMonitor)
                        {
                            return _merger.HasChanged(item, hasFileChangeMonitor, options.DirectoryService);
                        }

                        return false;
                    });
            }

            return providers;
        }

        public bool CanRefresh(BaseItem item)
        {
            return item is TItemType;
        }

        public bool CanRefreshPrimary(Type type)
        {
            return type == typeof(TItemType);
        }

        protected virtual Task<RefreshResult> RefreshWithProviders(
            MetadataResult<TItemType> metadata,
            TIdType id,
            MetadataRefreshOptions options,
            ICollection<IMetadataProvider> providers,
            ItemImageProvider imageService,
            bool isSavingMetadata,
            CancellationToken cancellationToken)
            => _merger.RunProvidersAsync(metadata, id, options, providers, imageService, isSavingMetadata, cancellationToken);

        protected virtual TItemType CreateNew()
        {
            return new TItemType();
        }

        /// <summary>
        /// Merges metadata from source into target.
        /// </summary>
        /// <param name="source">The source for new metadata.</param>
        /// <param name="target">The target to insert new metadata into.</param>
        /// <param name="lockedFields">The fields that are locked and should not be updated.</param>
        /// <param name="replaceData"><c>true</c> if existing data should be replaced.</param>
        /// <param name="mergeMetadataSettings"><c>true</c> if the metadata settings in target should be updated to match source.</param>
        /// <exception cref="ArgumentException">Thrown if source or target are null.</exception>
        protected virtual void MergeData(
            MetadataResult<TItemType> source,
            MetadataResult<TItemType> target,
            MetadataField[] lockedFields,
            bool replaceData,
            bool mergeMetadataSettings)
        {
            MergeBaseItemData(source, target, lockedFields, replaceData, mergeMetadataSettings);
        }

        internal static void MergeBaseItemData(
            MetadataResult<TItemType> sourceResult,
            MetadataResult<TItemType> targetResult,
            MetadataField[] lockedFields,
            bool replaceData,
            bool mergeMetadataSettings)
            => MetadataMerger<TItemType, TIdType>.MergeBaseItemData(sourceResult, targetResult, lockedFields, replaceData, mergeMetadataSettings);

        // Lets the services of the item types, including those of plugins, keep overriding how their data is merged.
        private sealed class ServiceMerger : MetadataMerger<TItemType, TIdType>
        {
            private readonly MetadataService<TItemType, TIdType> _service;

            public ServiceMerger(MetadataService<TItemType, TIdType> service)
                : base(service.Logger, service.ProviderManager)
            {
                _service = service;
            }

            protected override TItemType CreateNew() => _service.CreateNew();

            protected override void MergeData(
                MetadataResult<TItemType> source,
                MetadataResult<TItemType> target,
                MetadataField[] lockedFields,
                bool replaceData,
                bool mergeMetadataSettings)
                => _service.MergeData(source, target, lockedFields, replaceData, mergeMetadataSettings);
        }
    }
}
