using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Enrichment.Images;
using Jellyfin.Scanner.Enrichment.Probe;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Manager;

namespace Jellyfin.Scanner.Enrichment;

/// <summary>
/// Enriches items of one type, but stores nothing.
/// </summary>
/// <typeparam name="TItem">The type of the items.</typeparam>
/// <typeparam name="TLookup">The type of the lookup info that online providers receive.</typeparam>
internal abstract class MetadataEnricher<TItem, TLookup> : MetadataMerger<TItem, TLookup>, IMetadataEnricher
    where TItem : BaseItem, IHasLookupInfo<TLookup>, new()
    where TLookup : ItemLookupInfo, new()
{
    private readonly EnrichmentServices _services;

    /// <summary>
    /// Initializes a new instance of the <see cref="MetadataEnricher{TItem, TLookup}"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    protected MetadataEnricher(EnrichmentServices services)
        : base(services.Logger, services.ProviderManager)
    {
        _services = services;
    }

    /// <summary>
    /// Gets the server configuration.
    /// </summary>
    protected IServerConfigurationManager ConfigurationManager => _services.ConfigurationManager;

    /// <summary>
    /// Gets the file system.
    /// </summary>
    protected IFileSystem FileSystem => _services.FileSystem;

    /// <summary>
    /// Gets the loader of stored items.
    /// </summary>
    protected StoredItemLoader StoredItems => _services.StoredItems;

    /// <summary>
    /// Gets a value indicating whether a container is refreshed as a whole if something in it changed, because it takes most of its
    /// metadata from there.
    /// </summary>
    protected virtual bool IsRefreshedWithContent => false;

    /// <inheritdoc />
    public virtual bool CanEnrich(IdentifiedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        return item.Item.GetType() == typeof(TItem);
    }

    /// <inheritdoc />
    public async ValueTask<EnrichedItem> EnrichAsync(IdentifiedItem item, ScanContext context, EnrichmentOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);

        // A lookup for something that could not be identified would find something else.
        var isUnidentified = item.Identification?.IsAmbiguous == true;
        if (isUnidentified)
        {
            options = options with { RefreshOptions = options.RefreshOptions with { EnableRemoteProviders = false } };
        }

        var run = new EnrichmentRun(item, context, options);
        var (target, changes) = StoredItems.Load<TItem>(item);
        run.IsFirstRefresh = target.DateLastRefreshed == default;
        run.FileInfo = GetFileInfo(target, item);
        run.RequiresRefresh = RequiresRefresh(target, run);
        SetChildren(target, run);

        var imageProviders = _services.Images.GetProviders(target, run);
        var localImages = _services.Images.AddLocalImages(target, imageProviders, run);
        changes |= localImages.UpdateType;

        var wasFileModified = UpdateFileDates(target, run.FileInfo);
        run.WasFileModified = wasFileModified;
        if (wasFileModified)
        {
            changes |= ItemUpdateType.MetadataImport;
        }

        // The runtime is only the sum of what is in the item. Everything else can also be from somewhere else, such as an NFO file,
        // which is only read again if the item itself is refreshed. Or somebody has changed what is in it, such as a playlist.
        var isUpdated = run.IsFullRefresh || run.RefreshOptions.ForceSave || changes > ItemUpdateType.None;
        if ((isUpdated || run.HasChangedContent) && GetChildren(target, run) is { } children)
        {
            if (target is Folder folder)
            {
                changes |= ChildMetadata.UpdateCumulativeRunTimeTicks(folder, children);
            }

            if (isUpdated && !target.IsLocked)
            {
                changes |= UpdateFromChildren(target, children);
            }
        }

        changes |= UpdateDerivedValues(target, run) | target.OnMetadataChanged();

        var metadata = new MetadataResult<TItem> { Item = target };
        var probe = new MediaProbe();
        IReadOnlyList<ProbedFile> otherFiles = [];
        var failures = localImages.Failures;
        if (run.RefreshOptions.MetadataRefreshMode != MetadataRefreshMode.None)
        {
            var result = await _services.Providers.InvokeAsync(this, metadata, probe, run, _services.Images.ItemImages, cancellationToken).ConfigureAwait(false);
            changes |= result.UpdateType;
            failures += result.Failures;
            otherFiles = await _services.OtherFiles.ProbeAsync(target, run, cancellationToken).ConfigureAwait(false);
        }

        if (localImages.Failures == 0)
        {
            var result = await _services.Images
                .AddOtherImagesAsync(target, imageProviders, probe, m => HasChanged(target, m, context.DirectoryService), run, cancellationToken)
                .ConfigureAwait(false);
            changes |= result.UpdateType;
            failures += result.Failures;
        }

        // The providers may have changed what these are derived from.
        if (changes > ItemUpdateType.None)
        {
            changes |= UpdateDerivedValues(target, run);
        }

        // Images alone do not end the first refresh: the next scan still has to look for the metadata of a new item. And as long as
        // it is not clear what the item is, it has to look for that too.
        var isRefreshed = failures == 0
            && !isUnidentified
            && (run.RefreshOptions.MetadataRefreshMode > MetadataRefreshMode.ValidationOnly
                || (!run.IsFirstRefresh && run.RefreshOptions.ImageRefreshMode > MetadataRefreshMode.ValidationOnly));
        if (isRefreshed)
        {
            target.DateLastRefreshed = DateTime.UtcNow;
            changes |= target.OnMetadataChanged();
        }

        target.AfterMetadataRefresh();

        // Without the new date of a full refresh, the same items would be due again in every scan.
        var isFullyRefreshed = isRefreshed
            && (run.RefreshOptions.MetadataRefreshMode == MetadataRefreshMode.FullRefresh || run.RefreshOptions.ImageRefreshMode == MetadataRefreshMode.FullRefresh);

        // Something that stays unidentified would be written in every scan too.
        var isRefreshedAsAWhole = isUnidentified && item.ExistingItemId is not null ? run.IsForced : run.IsFullRefresh;
        var hasMetadataChanged = (changes & ~(ItemUpdateType.None | ItemUpdateType.ImageUpdate)) != 0 || isRefreshedAsAWhole || isFullyRefreshed;
        var hasImagesChanged = changes.HasFlag(ItemUpdateType.ImageUpdate);
        if (hasMetadataChanged || hasImagesChanged)
        {
            UpdateFileInfo(target, run.FileInfo);
        }

        return new EnrichedItem
        {
            Source = item,
            Item = target,
            People = _services.People.GetPeople(target, GetFoundPeople(target, metadata.People ?? probe.People), run),
            Images = target.ImageInfos,
            MediaStreams = probe.MediaStreams,
            Chapters = probe.Chapters,
            Attachments = probe.Attachments,
            WasProbed = probe.WasProbed,
            OtherFiles = otherFiles,
            WasFileModified = wasFileModified,
            IsFirstRefresh = run.IsFirstRefresh,
            MetadataChanged = hasMetadataChanged,
            ImagesChanged = hasImagesChanged,
            UpdateType = changes,
            IsUnidentified = isUnidentified
        };
    }

    /// <summary>
    /// Gets the items that a container takes metadata over from.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="run">The state of the enrichment.</param>
    /// <returns>The items, or <c>null</c> if it does not take over anything.</returns>
    protected virtual IReadOnlyList<BaseItem>? GetChildren(TItem item, EnrichmentRun run) => null;

    /// <summary>
    /// Updates what a container takes over from its children. Not called for locked items.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="children">What <see cref="GetChildren"/> returned.</param>
    /// <returns>What changed.</returns>
    protected virtual ItemUpdateType UpdateFromChildren(TItem item, IReadOnlyList<BaseItem> children) => ItemUpdateType.None;

    /// <summary>
    /// Updates values that follow from other values of the item, or from its parents.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="run">The state of the enrichment.</param>
    /// <returns>What changed.</returns>
    protected virtual ItemUpdateType UpdateDerivedValues(TItem item, EnrichmentRun run)
        => Update(item.PresentationUniqueKey, item.CreatePresentationUniqueKey(), v => item.PresentationUniqueKey = v);

    /// <summary>
    /// Gets the people that were found for the item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="found">The people that a provider or the tags of the file named, or <c>null</c> if there were none.</param>
    /// <returns>The people, or <c>null</c> if there were none, so that the item keeps the stored ones.</returns>
    protected virtual IReadOnlyList<PersonInfo>? GetFoundPeople(TItem item, IReadOnlyList<PersonInfo>? found) => found;

    /// <summary>
    /// Sets a value if it differs.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="current">The current value.</param>
    /// <param name="value">The value it should have.</param>
    /// <param name="setValue">Sets the value.</param>
    /// <returns>What changed.</returns>
    protected static ItemUpdateType Update<T>(T current, T value, Action<T> setValue)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return ItemUpdateType.None;
        }

        setValue(value);
        return ItemUpdateType.MetadataImport;
    }

    /// <summary>
    /// Replaces stored items with those that were enriched in this scan, and adds new ones.
    /// </summary>
    /// <param name="stored">The stored items.</param>
    /// <param name="run">The state of the enrichment.</param>
    /// <returns>The items as they will be stored.</returns>
    protected static IReadOnlyList<BaseItem> Combine(IEnumerable<BaseItem> stored, EnrichmentRun run)
    {
        var enriched = run.Children.ToDictionary(i => i.Id);
        return stored.Where(i => !enriched.ContainsKey(i.Id)).Concat(enriched.Values).ToList();
    }

    private bool RequiresRefresh(TItem item, EnrichmentRun run)
    {
        var interval = run.Options.LibraryOptions.AutomaticRefreshIntervalDays;
        return (interval > 0 && (DateTime.UtcNow - item.DateLastRefreshed).TotalDays >= interval)
            || (run.RefreshOptions.MetadataRefreshMode != MetadataRefreshMode.None
                && (HasNewDate(item, run) || (IsRefreshedWithContent && run.HasChangedContent)));
    }

    private static bool HasNewDate(TItem item, EnrichmentRun run)
    {
        // It is refreshed as a whole anyway.
        if (run.IsFirstRefresh)
        {
            return false;
        }

        return run.Source.File is null || run.FileInfo is not { } info || item is Folder
            ? item.RequiresRefresh()
            : item.DateModified != default && item.HasChanged(info.LastWriteTimeUtc);
    }

    private FileSystemMetadata? GetFileInfo(TItem item, IdentifiedItem source)
    {
        // The file system reports no dates for a folder, so there is only something to do if one is stored.
        if (string.IsNullOrEmpty(item.Path) || (source.IsContainer && item.DateModified == default))
        {
            return null;
        }

        return (ListedFile.Get(source.File) ?? FileSystem.GetFileSystemInfo(item.Path)) is { Exists: true } info ? info : null;
    }

    private void SetChildren(TItem item, EnrichmentRun run)
    {
        if (item is not Folder folder || run.Source.Container is not { } container)
        {
            return;
        }

        var stored = container.IsNew ? [] : StoredItems.GetChildren(run.Source);
        if (run.Children.Count > 0)
        {
            folder.Children = Combine(stored ?? folder.Children, run);
        }
        else if (stored is not null)
        {
            folder.Children = stored;
        }
    }

    // A provider can have changed them. And whatever has happened to the file since then, the next scan has to notice it.
    private static void UpdateFileInfo(TItem item, FileSystemMetadata? info)
    {
        if (!item.IsFileProtocol || info is null)
        {
            return;
        }

        item.DateModified = info.LastWriteTimeUtc;
        if (!info.IsDirectory)
        {
            item.Size = info.Length;
        }
    }

    private bool UpdateFileDates(TItem item, FileSystemMetadata? info)
    {
        if (info is null)
        {
            return false;
        }

        // A copy can keep the date of another file.
        var hasOtherSize = !info.IsDirectory && item.Size is { } size && size != info.Length;
        if (!hasOtherSize && !item.HasChanged(info.LastWriteTimeUtc))
        {
            return false;
        }

        item.DateModified = info.LastWriteTimeUtc;
        if (ConfigurationManager.GetMetadataConfiguration().UseFileCreationTimeForDateAdded && info.CreationTimeUtc > DateTime.MinValue)
        {
            item.DateCreated = info.CreationTimeUtc;
        }

        return true;
    }
}
