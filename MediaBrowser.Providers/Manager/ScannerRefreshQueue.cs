using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Manager;

/// <summary>
/// Turns metadata refreshes into requests to the new scanner.
/// </summary>
internal sealed class ScannerRefreshQueue
{
    private readonly ConcurrentDictionary<Guid, Guid> _queuedItems = new();
    private readonly Lazy<ILibraryScanner> _scanner;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScannerRefreshQueue"/> class.
    /// </summary>
    /// <param name="scanner">The scanner. It needs the provider manager, which needs this class.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="logger">The logger.</param>
    public ScannerRefreshQueue(Lazy<ILibraryScanner> scanner, ILibraryManager libraryManager, ILogger logger)
    {
        _scanner = scanner;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <summary>
    /// Gets the IDs of the items whose refresh is not complete.
    /// </summary>
    public IEnumerable<Guid> QueuedIds => _queuedItems.Values;

    /// <summary>
    /// Checks whether the scanner knows an item. Views, channels and Live TV are not made from files, so it has no use for them.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns><c>false</c> if the item still has to be refreshed the old way.</returns>
    public static bool Supports(BaseItem item)
        => item.SourceType == SourceType.Library && item is not (UserView or AggregateFolder or UserRootFolder or BasePluginFolder or Channel);

    /// <summary>
    /// Queues a refresh.
    /// </summary>
    /// <param name="itemId">The ID of the item.</param>
    /// <param name="options">The options.</param>
    /// <param name="priority">The priority.</param>
    /// <param name="queueUnsupported">Is called instead if the scanner does not know the item.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes with the refresh. It never fails.</returns>
    public async Task QueueAsync(Guid itemId, MetadataRefreshOptions options, RefreshPriority priority, Action queueUnsupported, CancellationToken cancellationToken)
    {
        var queueId = Guid.NewGuid();
        _queuedItems[queueId] = itemId;
        try
        {
            // Whoever asks does not wait for the database.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            if (_libraryManager.GetItemById(itemId) is not { } item)
            {
                return;
            }

            if (!Supports(item))
            {
                queueUnsupported();
                return;
            }

            await RefreshLibraryItemAsync(item, options, cancellationToken).ConfigureAwait(false);
            await Task.WhenAll(CreateRequests(item, options, priority).Select(_scanner.Value.QueueScan)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The server is shutting down.
        }
#pragma warning disable CA1031 // Nobody waits for this task.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Error refreshing item {ItemId}", itemId);
        }
        finally
        {
            _queuedItems.TryRemove(queueId, out _);
        }
    }

    /// <summary>
    /// Refreshes an item now.
    /// </summary>
    /// <param name="item">The item. The scanner stores a new instance and leaves this one as it is.</param>
    /// <param name="options">The options.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes with the refresh.</returns>
    public async Task RunAsync(BaseItem item, MetadataRefreshOptions options, CancellationToken cancellationToken)
    {
        await RefreshLibraryItemAsync(item, options, cancellationToken).ConfigureAwait(false);
        foreach (var request in CreateRequests(item, options, RefreshPriority.High))
        {
            var result = await _scanner.Value.RunAsync(request, null, cancellationToken).ConfigureAwait(false);
            result.ThrowIfNotCompleted(cancellationToken);
        }
    }

    // The scanner finds what is in a library. The library itself only has a name and images.
    private static Task RefreshLibraryItemAsync(BaseItem item, MetadataRefreshOptions options, CancellationToken cancellationToken)
        => item is CollectionFolder ? item.RefreshMetadata(options, cancellationToken) : Task.CompletedTask;

    private static ScanRefreshOptions Convert(MetadataRefreshOptions options)
        => new()
        {
            MetadataRefreshMode = options.MetadataRefreshMode,
            ImageRefreshMode = options.ImageRefreshMode,
            ReplaceAllMetadata = options.ReplaceAllMetadata,
            ReplaceAllImages = options.ReplaceAllImages,
            RegenerateTrickplay = options.RegenerateTrickplay,
            SearchResult = options.SearchResult
        };

    private static bool IncludesMoreThanDefault(MetadataRefreshOptions options)
        => options.MetadataRefreshMode > MetadataRefreshMode.Default
            || options.ImageRefreshMode > MetadataRefreshMode.Default
            || options.ReplaceAllMetadata
            || options.ReplaceAllImages
            || options.RegenerateTrickplay;

    private static IEnumerable<ScanRequest> CreateRequests(BaseItem item, MetadataRefreshOptions options, RefreshPriority priority)
    {
        // A refresh of a folder always includes a look for new and deleted files in it.
        if (item is CollectionFolder library)
        {
            var isFull = IncludesMoreThanDefault(options);
            yield return new ScanRequest
            {
                Mode = isFull ? ScanMode.Full : ScanMode.Incremental,
                LibraryIds = [library.Id],
                RefreshOptions = isFull ? Convert(options) : ScanRefreshOptions.Default,
                Priority = priority
            };

            // There are no media files in collections.
            if (isFull && library.CollectionType == CollectionType.boxsets)
            {
                yield return new ScanRequest { Mode = ScanMode.MetadataOnly, ItemIds = library.PhysicalFolderIds, RefreshOptions = Convert(options), Priority = priority };
            }

            yield break;
        }

        if (item is Folder && item.IsFileProtocol)
        {
            yield return new ScanRequest { Mode = ScanMode.Path, RootPaths = [item.Path], Priority = priority };
        }

        yield return new ScanRequest { Mode = ScanMode.MetadataOnly, ItemIds = [item.Id], RefreshOptions = Convert(options), Priority = priority };
    }
}
