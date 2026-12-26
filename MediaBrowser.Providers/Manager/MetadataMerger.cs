using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Manager;

/// <summary>
/// Runs the metadata providers of an item and merges what they return into it. Saves nothing: the item only changes in memory.
/// </summary>
/// <typeparam name="TItemType">The item type.</typeparam>
/// <typeparam name="TIdType">The type of the lookup info that remote providers receive.</typeparam>
public class MetadataMerger<TItemType, TIdType>
    where TItemType : BaseItem, IHasLookupInfo<TIdType>, new()
    where TIdType : ItemLookupInfo, new()
{
    private readonly ILogger _logger;
    private readonly IProviderManager _providerManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="MetadataMerger{TItemType, TIdType}"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="providerManager">The provider manager, used to download images that local metadata refers to.</param>
    public MetadataMerger(ILogger logger, IProviderManager providerManager)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(providerManager);

        _logger = logger;
        _providerManager = providerManager;
    }

    /// <summary>
    /// Selects the providers to run. Outside a full refresh, those are only the ones that report a change, and the ones
    /// whose result depends on them.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="enabledProviders">The providers that are enabled for the item, in the order they run.</param>
    /// <param name="options">The refresh options.</param>
    /// <param name="isFirstRefresh">Whether the item was never refreshed before.</param>
    /// <param name="requiresRefresh">Whether the item is due for a refresh.</param>
    /// <returns>The providers to run.</returns>
    public IReadOnlyList<IMetadataProvider> SelectProviders(
        BaseItem item,
        IEnumerable<IMetadataProvider> enabledProviders,
        MetadataRefreshOptions options,
        bool isFirstRefresh,
        bool requiresRefresh)
    {
        // Get providers to refresh
        var providers = enabledProviders.ToList();

        var metadataRefreshMode = options.MetadataRefreshMode;

        // Run all if either of these flags are true
        var runAllProviders = options.ReplaceAllMetadata ||
            metadataRefreshMode == MetadataRefreshMode.FullRefresh ||
            (isFirstRefresh && metadataRefreshMode >= MetadataRefreshMode.Default) ||
            (requiresRefresh && metadataRefreshMode >= MetadataRefreshMode.Default);

        if (!runAllProviders)
        {
            var providersWithChanges = providers
                .Where(i =>
                {
                    if (i is IHasItemChangeMonitor hasFileChangeMonitor)
                    {
                        return HasChanged(item, hasFileChangeMonitor, options.DirectoryService);
                    }

                    return false;
                })
                .ToList();

            if (providersWithChanges.Count == 0)
            {
                providers = [];
            }
            else
            {
                var anyRemoteProvidersChanged = providersWithChanges.OfType<IRemoteMetadataProvider>()
                    .Any();

                var anyLocalProvidersChanged = providersWithChanges.OfType<ILocalMetadataProvider>()
                    .Any();

                var anyLocalPreRefreshProvidersChanged = providersWithChanges.OfType<IPreRefreshProvider>()
                    .Any();

                providers = providers.Where(i =>
                {
                    // If any provider reports a change, always run local ones as well
                    if (i is ILocalMetadataProvider)
                    {
                        return anyRemoteProvidersChanged || anyLocalProvidersChanged || anyLocalPreRefreshProvidersChanged;
                    }

                    // If any remote providers changed, run them all so that priorities can be honored
                    if (i is IRemoteMetadataProvider)
                    {
                        if (options.MetadataRefreshMode == MetadataRefreshMode.ValidationOnly)
                        {
                            return false;
                        }

                        return anyRemoteProvidersChanged;
                    }

                    // Run custom refresh providers if they report a change or any remote providers change
                    return anyRemoteProvidersChanged || providersWithChanges.Contains(i);
                }).ToList();
            }
        }

        return providers;
    }

    /// <summary>
    /// Runs the providers and merges their results into the item.
    /// </summary>
    /// <param name="metadata">The item and its people. Both are updated.</param>
    /// <param name="id">The lookup info for remote providers.</param>
    /// <param name="options">The refresh options.</param>
    /// <param name="providers">The providers to run.</param>
    /// <param name="imageService">Merges the images that local providers return.</param>
    /// <param name="isSavingMetadata">Whether metadata is saved to local files, which a full replacement then does not read.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What changed, and how many providers failed.</returns>
    public async Task<RefreshResult> RunProvidersAsync(
        MetadataResult<TItemType> metadata,
        TIdType id,
        MetadataRefreshOptions options,
        ICollection<IMetadataProvider> providers,
        ItemImageProvider imageService,
        bool isSavingMetadata,
        CancellationToken cancellationToken)
    {
        var refreshResult = new RefreshResult
        {
            UpdateType = ItemUpdateType.None
        };

        var item = metadata.Item;

        var customProviders = providers.OfType<ICustomMetadataProvider<TItemType>>().ToList();
        var logName = !item.IsFileProtocol ? item.Name ?? item.Path : item.Path ?? item.Name;

        foreach (var provider in customProviders.Where(i => i is IPreRefreshProvider))
        {
            await RunCustomProvider(provider, item, logName, options, refreshResult, cancellationToken).ConfigureAwait(false);
        }

        if (item.IsLocked)
        {
            return refreshResult;
        }

        var temp = new MetadataResult<TItemType>
        {
            Item = CreateNew()
        };
        temp.Item.Path = item.Path;
        temp.Item.Id = item.Id;
        temp.Item.ParentIndexNumber = item.ParentIndexNumber;
        temp.Item.PreferredMetadataCountryCode = item.PreferredMetadataCountryCode;
        temp.Item.PreferredMetadataLanguage = item.PreferredMetadataLanguage;

        var foundImageTypes = new List<ImageType>();

        // Do not execute local providers if we are identifying or replacing with local metadata saving enabled
        if (options.SearchResult is null && !(isSavingMetadata && options.ReplaceAllMetadata))
        {
            foreach (var provider in providers.OfType<ILocalMetadataProvider<TItemType>>())
            {
                var providerName = provider.GetType().Name;
                _logger.LogDebug("Running {Provider} for {Item}", providerName, logName);

                var itemInfo = new ItemInfo(item);

                try
                {
                    var localItem = await provider.GetMetadata(itemInfo, options.DirectoryService, cancellationToken).ConfigureAwait(false);

                    if (localItem.HasMetadata)
                    {
                        foreach (var remoteImage in localItem.RemoteImages)
                        {
                            try
                            {
                                if (item.ImageInfos.Any(x => x.Type == remoteImage.Type)
                                    && !options.IsReplacingImage(remoteImage.Type))
                                {
                                    continue;
                                }

                                await _providerManager.SaveImage(item, remoteImage.Url, remoteImage.Type, null, cancellationToken).ConfigureAwait(false);
                                refreshResult.UpdateType |= ItemUpdateType.ImageUpdate;

                                // remember imagetype that has just been downloaded
                                foundImageTypes.Add(remoteImage.Type);
                            }
                            catch (HttpRequestException ex)
                            {
                                _logger.LogError(ex, "Could not save {ImageType} image: {Url}", Enum.GetName(remoteImage.Type), remoteImage.Url);
                            }
                        }

                        if (foundImageTypes.Count > 0)
                        {
                            imageService.UpdateReplaceImages(options, foundImageTypes);
                        }

                        if (imageService.MergeImages(item, localItem.Images, options))
                        {
                            refreshResult.UpdateType |= ItemUpdateType.ImageUpdate;
                        }

                        MergeData(localItem, temp, [], false, true);
                        refreshResult.UpdateType |= ItemUpdateType.MetadataImport;

                        break;
                    }

                    _logger.LogDebug("{Provider} returned no metadata for {Item}", providerName, logName);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in {Provider} for {Item}", provider.Name, logName);

                    // If a local provider fails, consider that a failure
                    refreshResult.ErrorMessage = ex.Message;
                }
            }
        }

        var hasRemoteMetadata = false;
        var isLocalLocked = temp.Item.IsLocked;
        if (!isLocalLocked && (options.ReplaceAllMetadata || options.MetadataRefreshMode > MetadataRefreshMode.ValidationOnly))
        {
            var remoteProviders = providers.OfType<IRemoteMetadataProvider<TItemType, TIdType>>();

            // When identifying, run the provider the user picked first so the correct IDs are used.
            if (!string.IsNullOrEmpty(options.SearchResult?.SearchProviderName))
            {
                remoteProviders = remoteProviders
                    .OrderBy(i => string.Equals(i.Name, options.SearchResult.SearchProviderName, StringComparison.OrdinalIgnoreCase) ? 0 : 1);
            }

            var remoteResult = await ExecuteRemoteProviders(temp, logName, false, id, remoteProviders, cancellationToken).ConfigureAwait(false);

            hasRemoteMetadata = remoteResult.UpdateType.HasFlag(ItemUpdateType.MetadataDownload);
            refreshResult.UpdateType |= remoteResult.UpdateType;
            refreshResult.ErrorMessage = remoteResult.ErrorMessage;
            refreshResult.Failures += remoteResult.Failures;
        }

        if (providers.Any(i => i is not ICustomMetadataProvider))
        {
            if (refreshResult.UpdateType > ItemUpdateType.None)
            {
                // Erasing the old values is only safe when a remote provider returned something to
                // replace them with. If every one of them failed there is no replacement, and wiping the
                // item would turn a provider being temporarily unreachable into permanent data loss.
                // A single failure is not enough: Identify asks for the erasure precisely because the
                // previous match was wrong, and an unrelated provider throwing must not undo that.
                if (!options.RemoveOldMetadata || (refreshResult.Failures > 0 && !hasRemoteMetadata))
                {
                    // Add existing metadata to provider result if it does not exist there
                    MergeData(metadata, temp, [], false, false);
                }

                if (isLocalLocked)
                {
                    MergeData(temp, metadata, item.LockedFields, true, true);
                }
                else
                {
                    var shouldReplace = (options.MetadataRefreshMode > MetadataRefreshMode.ValidationOnly && options.ReplaceAllMetadata)
                        // Case for Scan for new and updated files
                        || (options.MetadataRefreshMode == MetadataRefreshMode.Default && !options.ReplaceAllMetadata);
                    MergeData(temp, metadata, item.LockedFields, shouldReplace, true);
                }
            }
        }

        foreach (var provider in customProviders.Where(i => i is not IPreRefreshProvider))
        {
            await RunCustomProvider(provider, item, logName, options, refreshResult, cancellationToken).ConfigureAwait(false);
        }

        return refreshResult;
    }

    private async Task RunCustomProvider(ICustomMetadataProvider<TItemType> provider, TItemType item, string logName, MetadataRefreshOptions options, RefreshResult refreshResult, CancellationToken cancellationToken)
    {
        _logger.LogDebug("Running {Provider} for {Item}", provider.GetType().Name, logName);

        try
        {
            refreshResult.UpdateType |= await provider.FetchAsync(item, options, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            refreshResult.Failures++;
            refreshResult.ErrorMessage = ex.Message;
            _logger.LogError(ex, "Error in {Provider} for {Item}", provider.Name, logName);
        }
    }

    /// <summary>
    /// Creates the empty item that provider results are collected in.
    /// </summary>
    /// <returns>The item.</returns>
    protected virtual TItemType CreateNew()
    {
        return new TItemType();
    }

    private async Task<RefreshResult> ExecuteRemoteProviders(MetadataResult<TItemType> temp, string logName, bool replaceData, TIdType id, IEnumerable<IRemoteMetadataProvider<TItemType, TIdType>> providers, CancellationToken cancellationToken)
    {
        var refreshResult = new RefreshResult();
        var preferredLanguage = id.MetadataLanguage;

        var overviewIsFallback = false;
        var taglineIsFallback = false;

        MergeNewData(temp.Item, id);

        foreach (var provider in providers)
        {
            var providerName = provider.GetType().Name;
            _logger.LogDebug("Running {Provider} for {Item}", providerName, logName);

            try
            {
                var result = await provider.GetMetadata(id, cancellationToken).ConfigureAwait(false);

                if (result.HasMetadata)
                {
                    result.Provider = provider.Name;

                    if (MetadataLanguageUtils.MatchesPreferredLanguage(result.ResultLanguage, preferredLanguage))
                    {
                        if (overviewIsFallback && !string.IsNullOrEmpty(result.Item.Overview))
                        {
                            temp.Item.Overview = null;
                            overviewIsFallback = false;
                        }

                        if (taglineIsFallback && !string.IsNullOrEmpty(result.Item.Tagline))
                        {
                            temp.Item.Tagline = null;
                            taglineIsFallback = false;
                        }
                    }
                    else
                    {
                        overviewIsFallback |= string.IsNullOrEmpty(temp.Item.Overview) && !string.IsNullOrEmpty(result.Item.Overview);
                        taglineIsFallback |= string.IsNullOrEmpty(temp.Item.Tagline) && !string.IsNullOrEmpty(result.Item.Tagline);
                    }

                    LogInvalidProviderIds(result, providerName, logName);

                    MergeData(result, temp, [], replaceData, false);
                    MergeNewData(temp.Item, id);

                    refreshResult.UpdateType |= ItemUpdateType.MetadataDownload;
                }
                else
                {
                    _logger.LogDebug("{Provider} returned no metadata for {Item}", providerName, logName);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                refreshResult.Failures++;
                refreshResult.ErrorMessage = ex.Message;
                _logger.LogError(ex, "Error in {Provider} for {Item}", provider.Name, logName);
            }
        }

        return refreshResult;
    }

    /// <summary>
    /// Reports the ids a provider returned that cannot belong to the provider they are filed under.
    /// </summary>
    /// <remarks>
    /// The ids are dropped when merging, this names the provider that produced them so the source of a
    /// recurring bad id can be found.
    /// </remarks>
    private void LogInvalidProviderIds(MetadataResult<TItemType> result, string providerName, string logName)
    {
        if (!_logger.IsEnabled(LogLevel.Debug))
        {
            return;
        }

        LogInvalidProviderIds(result.Item?.ProviderIds, providerName, logName, null);

        if (result.People is null)
        {
            return;
        }

        foreach (var person in result.People)
        {
            LogInvalidProviderIds(person.ProviderIds, providerName, logName, person.Name);
        }
    }

    private void LogInvalidProviderIds(IReadOnlyDictionary<string, string>? providerIds, string providerName, string logName, string? personName)
    {
        if (providerIds is null)
        {
            return;
        }

        foreach (var (key, value) in providerIds)
        {
            if (ProviderIdsExtensions.IsValidProviderId(key, value))
            {
                continue;
            }

            if (personName is null)
            {
                _logger.LogDebug("Discarding {Key} id '{Value}' returned by {Provider} for {Item}", key, value, providerName, logName);
            }
            else
            {
                _logger.LogDebug("Discarding {Key} id '{Value}' returned by {Provider} for {Person} of {Item}", key, value, providerName, personName, logName);
            }
        }
    }

    private void MergeNewData(TItemType source, TIdType lookupInfo)
    {
        // Copy new provider id's that may have been obtained
        foreach (var providerId in source.ProviderIds)
        {
            var key = providerId.Key;

            if (!ProviderIdsExtensions.IsValidProviderId(key, providerId.Value))
            {
                continue;
            }

            // Don't replace existing Id's, unless the one already there is unusable - handing that
            // one to the providers that have yet to run is what makes them fail.
            if (!lookupInfo.ProviderIds.TryGetValue(key, out var existingId)
                || !ProviderIdsExtensions.IsValidProviderId(key, existingId))
            {
                lookupInfo.ProviderIds[key] = providerId.Value;
            }
        }
    }

    /// <summary>
    /// Asks a provider whether something changed. One that fails did not report a change.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="changeMonitor">The provider.</param>
    /// <param name="directoryService">The directory service.</param>
    /// <returns><c>true</c> if the provider reports a change.</returns>
    public bool HasChanged(BaseItem item, IHasItemChangeMonitor changeMonitor, IDirectoryService directoryService)
    {
        try
        {
            var hasChanged = changeMonitor.HasChanged(item, directoryService);

            if (hasChanged)
            {
                _logger.LogDebug("{Monitor} reports change to {Item}", changeMonitor.GetType().Name, item.Path ?? item.Name);
            }

            return hasChanged;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in {Monitor}.HasChanged", changeMonitor.GetType().Name);
            return false;
        }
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
    {
        var source = sourceResult.Item;
        var target = targetResult.Item;

        ArgumentNullException.ThrowIfNull(sourceResult);
        ArgumentNullException.ThrowIfNull(targetResult);

        if (!lockedFields.Contains(MetadataField.Name))
        {
            if (replaceData || string.IsNullOrEmpty(target.Name))
            {
                // Safeguard against incoming data having an empty name
                if (!string.IsNullOrWhiteSpace(source.Name))
                {
                    target.Name = source.Name;
                }
            }
        }

        if (replaceData || string.IsNullOrEmpty(target.OriginalTitle))
        {
            target.OriginalTitle = source.OriginalTitle;
        }

        if (replaceData || string.IsNullOrEmpty(target.HomePageUrl))
        {
            target.HomePageUrl = source.HomePageUrl;
        }

        if (replaceData || string.IsNullOrEmpty(target.OriginalLanguage))
        {
            target.OriginalLanguage = source.OriginalLanguage;
        }

        if (replaceData || !target.CommunityRating.HasValue)
        {
            target.CommunityRating = source.CommunityRating;
        }

        if (replaceData || !target.EndDate.HasValue)
        {
            target.EndDate = source.EndDate;
        }

        if (!lockedFields.Contains(MetadataField.Genres))
        {
            if (replaceData || target.Genres.Length == 0)
            {
                target.Genres = source.Genres;
            }
        }

        if (replaceData || !target.IndexNumber.HasValue)
        {
            target.IndexNumber = source.IndexNumber;
        }

        if (!lockedFields.Contains(MetadataField.OfficialRating))
        {
            if (replaceData || string.IsNullOrEmpty(target.OfficialRating))
            {
                target.OfficialRating = source.OfficialRating;
            }
        }

        if (replaceData || string.IsNullOrEmpty(target.CustomRating))
        {
            target.CustomRating = source.CustomRating;
        }

        if (replaceData || string.IsNullOrEmpty(target.Tagline))
        {
            target.Tagline = source.Tagline;
        }

        if (!lockedFields.Contains(MetadataField.Overview))
        {
            if (replaceData || string.IsNullOrEmpty(target.Overview))
            {
                target.Overview = source.Overview;
            }
        }

        if (replaceData || !target.ParentIndexNumber.HasValue)
        {
            target.ParentIndexNumber = source.ParentIndexNumber;
        }

        if (!lockedFields.Contains(MetadataField.Cast))
        {
            RemoveInvalidProviderIds(sourceResult.People);
            RemoveInvalidProviderIds(targetResult.People);

            if (replaceData || targetResult.People is null || targetResult.People.Count == 0)
            {
                targetResult.People = sourceResult.People;
            }
            else if (sourceResult.People is not null && sourceResult.People.Count > 0)
            {
                MergePeople(sourceResult.People, targetResult.People);
            }
        }

        if (replaceData || !target.PremiereDate.HasValue)
        {
            target.PremiereDate = source.PremiereDate;
        }

        if (replaceData || target.ProductionYear is null)
        {
            target.ProductionYear = source.ProductionYear;
        }

        if (!lockedFields.Contains(MetadataField.Runtime))
        {
            if (replaceData || !target.RunTimeTicks.HasValue)
            {
                if (target is not Audio && target is not Video && target is not Book)
                {
                    target.RunTimeTicks = source.RunTimeTicks;
                }
            }
        }

        if (!lockedFields.Contains(MetadataField.Studios))
        {
            if (replaceData || target.Studios.Length == 0)
            {
                target.Studios = source.Studios;
            }
            else
            {
                target.Studios = target.Studios.Concat(source.Studios).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }

        if (!lockedFields.Contains(MetadataField.Tags))
        {
            if (replaceData || target.Tags.Length == 0)
            {
                target.Tags = source.Tags;
            }
            else
            {
                target.Tags = target.Tags.Concat(source.Tags).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }

        if (!lockedFields.Contains(MetadataField.ProductionLocations))
        {
            if (replaceData || target.ProductionLocations.Length == 0)
            {
                target.ProductionLocations = source.ProductionLocations;
            }
            else
            {
                target.ProductionLocations = target.ProductionLocations.Concat(source.ProductionLocations).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }

        foreach (var id in source.ProviderIds)
        {
            var key = id.Key;

            // An id that cannot belong to the provider it is filed under only breaks that provider on
            // the next refresh, so never let one in - not even when replacing all metadata.
            if (!ProviderIdsExtensions.IsValidProviderId(key, id.Value))
            {
                continue;
            }

            // Don't replace existing Id's, unless the stored one is unusable - that one is the bad
            // match the refresh is meant to repair.
            if (replaceData
                || !target.ProviderIds.TryGetValue(key, out var existingId)
                || !ProviderIdsExtensions.IsValidProviderId(key, existingId))
            {
                target.ProviderIds[key] = id.Value;
            }
        }

        // A bad id no provider offered a replacement for still has to go, otherwise the item keeps
        // failing the same way on every refresh.
        foreach (var key in target.ProviderIds
            .Where(id => !ProviderIdsExtensions.IsValidProviderId(id.Key, id.Value))
            .Select(id => id.Key)
            .ToArray())
        {
            target.ProviderIds.Remove(key);
        }

        if (replaceData || !target.CriticRating.HasValue)
        {
            target.CriticRating = source.CriticRating;
        }

        if (replaceData || target.RemoteTrailers.Count == 0)
        {
            target.RemoteTrailers = source.RemoteTrailers;
        }
        else
        {
            target.RemoteTrailers = target.RemoteTrailers.Concat(source.RemoteTrailers).DistinctBy(t => t.Url).ToArray();
        }

        MergeAlbumArtist(source, target, replaceData);
        MergeVideoInfo(source, target, replaceData);
        MergeDisplayOrder(source, target, replaceData);

        if (replaceData || string.IsNullOrEmpty(target.ForcedSortName))
        {
            var forcedSortName = source.ForcedSortName;
            if (!string.IsNullOrEmpty(forcedSortName))
            {
                target.ForcedSortName = forcedSortName;
            }
        }

        if (mergeMetadataSettings)
        {
            if (replaceData || !target.IsLocked)
            {
                target.IsLocked = target.IsLocked || source.IsLocked;
            }

            if (target.LockedFields.Length == 0)
            {
                target.LockedFields = source.LockedFields;
            }
            else
            {
                target.LockedFields = target.LockedFields.Concat(source.LockedFields).Distinct().ToArray();
            }

            if (source.DateCreated != DateTime.MinValue)
            {
                target.DateCreated = source.DateCreated;
            }

            if (replaceData || source.DateModified != DateTime.MinValue)
            {
                target.DateModified = source.DateModified;
            }

            if (replaceData || string.IsNullOrEmpty(target.PreferredMetadataCountryCode))
            {
                target.PreferredMetadataCountryCode = source.PreferredMetadataCountryCode;
            }

            if (replaceData || string.IsNullOrEmpty(target.PreferredMetadataLanguage))
            {
                target.PreferredMetadataLanguage = source.PreferredMetadataLanguage;
            }
        }
    }

    private static void RemoveInvalidProviderIds(IReadOnlyList<PersonInfo>? people)
    {
        if (people is null)
        {
            return;
        }

        foreach (var person in people)
        {
            if (person.ProviderIds is null || person.ProviderIds.Count == 0)
            {
                continue;
            }

            var invalidKeys = person.ProviderIds
                .Where(id => !ProviderIdsExtensions.IsValidProviderId(id.Key, id.Value))
                .Select(id => id.Key)
                .ToArray();

            foreach (var key in invalidKeys)
            {
                person.ProviderIds.Remove(key);
            }
        }
    }

    private static void MergePeople(IReadOnlyList<PersonInfo> source, IReadOnlyList<PersonInfo> target)
    {
        var sourceByName = source.ToLookup(p => p.Name.RemoveDiacritics(), StringComparer.OrdinalIgnoreCase);
        var targetByName = target.ToLookup(p => p.Name.RemoveDiacritics(), StringComparer.OrdinalIgnoreCase);

        foreach (var name in targetByName.Select(g => g.Key))
        {
            var targetPeople = targetByName[name].ToArray();
            var sourcePeople = sourceByName[name].ToArray();

            if (sourcePeople.Length == 0)
            {
                continue;
            }

            for (int i = 0; i < targetPeople.Length; i++)
            {
                var person = targetPeople[i];
                var personInSource = i < sourcePeople.Length ? sourcePeople[i] : sourcePeople[0];

                foreach (var providerId in personInSource.ProviderIds)
                {
                    person.ProviderIds.TryAdd(providerId.Key, providerId.Value);
                }

                if (string.IsNullOrWhiteSpace(person.ImageUrl))
                {
                    person.ImageUrl = personInSource.ImageUrl;
                }

                if (!string.IsNullOrWhiteSpace(personInSource.Role) && string.IsNullOrWhiteSpace(person.Role))
                {
                    person.Role = personInSource.Role;
                }

                if (personInSource.SortOrder.HasValue && !person.SortOrder.HasValue)
                {
                    person.SortOrder = personInSource.SortOrder;
                }
            }
        }
    }

    private static void MergeDisplayOrder(BaseItem source, BaseItem target, bool replaceData)
    {
        if (source is IHasDisplayOrder sourceHasDisplayOrder
            && target is IHasDisplayOrder targetHasDisplayOrder)
        {
            if (replaceData || string.IsNullOrEmpty(targetHasDisplayOrder.DisplayOrder))
            {
                var displayOrder = sourceHasDisplayOrder.DisplayOrder;
                if (!string.IsNullOrWhiteSpace(displayOrder))
                {
                    targetHasDisplayOrder.DisplayOrder = displayOrder;
                }
            }
        }
    }

    private static void MergeAlbumArtist(BaseItem source, BaseItem target, bool replaceData)
    {
        if (source is IHasAlbumArtist sourceHasAlbumArtist
            && target is IHasAlbumArtist targetHasAlbumArtist)
        {
            if (replaceData || targetHasAlbumArtist.AlbumArtists.Count == 0)
            {
                targetHasAlbumArtist.AlbumArtists = sourceHasAlbumArtist.AlbumArtists;
            }
            else if (sourceHasAlbumArtist.AlbumArtists.Count > 0)
            {
                targetHasAlbumArtist.AlbumArtists = targetHasAlbumArtist.AlbumArtists.Concat(sourceHasAlbumArtist.AlbumArtists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }
    }

    private static void MergeVideoInfo(BaseItem source, BaseItem target, bool replaceData)
    {
        if (source is Video sourceCast && target is Video targetCast)
        {
            if (sourceCast.Video3DFormat.HasValue && (replaceData || !targetCast.Video3DFormat.HasValue))
            {
                targetCast.Video3DFormat = sourceCast.Video3DFormat;
            }
        }
    }
}
