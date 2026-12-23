using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Enrichment.Probe;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Manager;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Enrichment.Images;

/// <summary>
/// Finds the images of an item: first local files, then, in the order that the library options define, images made from the
/// media file and images from online providers. Those are saved to the metadata folder of the item, or next to the media if
/// the library is set up that way.
/// </summary>
internal sealed class ImageEnricher
{
    private readonly IProviderManager _providerManager;
    private readonly ProviderThrottle _throttle;
    private readonly ILogger<ImageEnricher> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ImageEnricher"/> class.
    /// </summary>
    /// <param name="providerManager">The provider manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="throttle">The limits of online providers.</param>
    /// <param name="logger">The logger.</param>
    public ImageEnricher(IProviderManager providerManager, IFileSystem fileSystem, ProviderThrottle throttle, ILogger<ImageEnricher> logger)
    {
        _providerManager = providerManager;
        _throttle = throttle;
        _logger = logger;
        ItemImages = new LimitedItemImageProvider(logger, providerManager, fileSystem, throttle);
    }

    /// <summary>
    /// Gets the class that decides which images an item needs.
    /// </summary>
    public ItemImageProvider ItemImages { get; }

    /// <summary>
    /// Gets the image providers that are enabled for an item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="run">The state of the enrichment.</param>
    /// <returns>The providers, in the order they run.</returns>
    public IReadOnlyList<IImageProvider> GetProviders(BaseItem item, EnrichmentRun run)
        => _providerManager.GetImageProviders(item, run.RefreshOptions)
            .Where(p => run.Options.RefreshOptions.EnableRemoteProviders || p is not IRemoteImageProvider)
            .ToList();

    /// <summary>
    /// Removes images whose file is gone, and adds new local ones.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="providers">The enabled providers.</param>
    /// <param name="run">The state of the enrichment.</param>
    /// <returns>What changed, and whether a provider failed.</returns>
    public RefreshResult AddLocalImages(BaseItem item, IReadOnlyList<IImageProvider> providers, EnrichmentRun run)
    {
        var result = new RefreshResult { UpdateType = ItemUpdateType.None };
        if (run.RefreshOptions.ReplaceAllImages && run.RefreshOptions.RemoveOldMetadata && ItemImages.RemoveImages(item))
        {
            result.UpdateType |= ItemUpdateType.ImageUpdate;
        }

        // The local files are about to be replaced, so new ones are not of interest.
        if (run.RefreshOptions.ReplaceAllImages && item.IsSaveLocalMetadataEnabled())
        {
            if (item.ValidateImages())
            {
                result.UpdateType |= ItemUpdateType.ImageUpdate;
            }

            return result;
        }

        try
        {
            if (ItemImages.ValidateImages(item, providers.OfType<ILocalImageProvider>(), run.RefreshOptions))
            {
                result.UpdateType |= ItemUpdateType.ImageUpdate;
            }
        }
#pragma warning disable CA1031 // A broken plugin must not stop the scan.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            result.Failures++;
            _logger.LogError(ex, "Error validating images for {Item}", item.Path ?? item.Name);
        }

        return result;
    }

    /// <summary>
    /// Adds the missing images from the media file and from online providers.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="providers">The enabled providers.</param>
    /// <param name="probe">The probe of the file.</param>
    /// <param name="hasChanged">Asks a provider whether something changed.</param>
    /// <param name="run">The state of the enrichment.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What changed, and how many providers failed.</returns>
    public async Task<RefreshResult> AddOtherImagesAsync(
        BaseItem item,
        IReadOnlyList<IImageProvider> providers,
        MediaProbe probe,
        Func<IHasItemChangeMonitor, bool> hasChanged,
        EnrichmentRun run,
        CancellationToken cancellationToken)
    {
        // Online images do not change on their own, so once the item has its images only a full refresh looks again.
        var runsAll = run.IsFirstRefresh || run.RefreshOptions.ImageRefreshMode == MetadataRefreshMode.FullRefresh;
        var pickedProvider = run.RefreshOptions.SearchResult?.SearchProviderName;
        var selected = providers
            .Where(p => p is not ILocalImageProvider && (runsAll || (p is IHasItemChangeMonitor monitor && hasChanged(monitor))))

            // Whoever identifies an item has seen the image of that provider.
            .OrderBy(p => !string.IsNullOrEmpty(pickedProvider) && string.Equals(p.Name, pickedProvider, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Select(p => probe.WasProbed && p is IStreamImageProvider extractor ? new ScanImageExtractor(extractor, probe) : p)
            .Select(p => p is IRemoteImageProvider remote && _throttle.IsLimited(p.Name) ? new LimitedImageProvider(remote, _throttle) : p)
            .ToList();

        return run.RefreshOptions.ImageRefreshMode <= MetadataRefreshMode.ValidationOnly || selected.Count == 0
            ? new RefreshResult { UpdateType = ItemUpdateType.None }
            : await ItemImages.RefreshImages(item, run.Options.LibraryOptions, selected, run.RefreshOptions, cancellationToken).ConfigureAwait(false);
    }
}
