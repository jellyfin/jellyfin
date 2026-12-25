using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
/// Turns metadata refreshes into requests to the scanner.
/// </summary>
internal sealed class ScannerRefreshQueue : IDisposable
{
    // A channel queues all its items at once, and each can download something.
    private readonly SemaphoreSlim _singleItems = new(1, 1);
    private readonly ConcurrentDictionary<Guid, Guid> _queuedItems = new();
    private readonly Lazy<ILibraryScanner> _scanner;
    private readonly Lazy<IItemRefresher> _refresher;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScannerRefreshQueue"/> class.
    /// </summary>
    /// <param name="scanner">The scanner. It needs the provider manager, which needs this class.</param>
    /// <param name="refresher">Refreshes items that the scanner does not know.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="logger">The logger.</param>
    public ScannerRefreshQueue(Lazy<ILibraryScanner> scanner, Lazy<IItemRefresher> refresher, ILibraryManager libraryManager, ILogger logger)
    {
        _scanner = scanner;
        _refresher = refresher;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <summary>
    /// Gets the IDs of the items whose refresh is not complete.
    /// </summary>
    public IEnumerable<Guid> QueuedIds => _queuedItems.Values;

    /// <summary>
    /// Checks whether the scanner knows an item. Views, channels and Live TV are not made from files, so a scan does not find them.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns><c>false</c> if the item is refreshed on its own.</returns>
    public static bool Supports(BaseItem item)
        => item.SourceType == SourceType.Library && item is not (UserView or AggregateFolder or UserRootFolder or BasePluginFolder or Channel);

    /// <summary>
    /// Queues a refresh.
    /// </summary>
    /// <param name="itemId">The ID of the item.</param>
    /// <param name="options">The options.</param>
    /// <param name="priority">The priority.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes with the refresh. It never fails.</returns>
    public async Task QueueAsync(Guid itemId, MetadataRefreshOptions options, RefreshPriority priority, CancellationToken cancellationToken)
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
                await _singleItems.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await _refresher.Value.RefreshAsync(item, options, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _singleItems.Release();
                }

                return;
            }

            await RefreshLibraryItemAsync(item, options, cancellationToken).ConfigureAwait(false);
            foreach (var request in CreateRequests(item, options, priority))
            {
                // They build on each other, and the scanner would run a search for files and a refresh at the same time.
                await _scanner.Value.QueueScan(request).ConfigureAwait(false);
            }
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
    /// <param name="item">The item. A scan stores a new instance and leaves this one as it is.</param>
    /// <param name="options">The options.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes with the refresh.</returns>
    public async Task RunAsync(BaseItem item, MetadataRefreshOptions options, CancellationToken cancellationToken)
    {
        if (!Supports(item))
        {
            await _refresher.Value.RefreshAsync(item, options, cancellationToken).ConfigureAwait(false);
            return;
        }

        await RefreshLibraryItemAsync(item, options, cancellationToken).ConfigureAwait(false);
        foreach (var request in CreateRequests(item, options, RefreshPriority.High))
        {
            // Whoever identifies an item waits for that, and not for a scan of its library that has to end first.
            if (request.Mode == ScanMode.ScanPaths && options.SearchResult is not null)
            {
                _ = _scanner.Value.QueueScan(request);
                continue;
            }

            var result = await _scanner.Value.RunAsync(request, null, cancellationToken).ConfigureAwait(false);
            result.ThrowIfNotCompleted(cancellationToken);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _singleItems.Dispose();

    private static bool IncludesMoreThanDefault(MetadataRefreshOptions options)
        => options.MetadataRefreshMode > MetadataRefreshMode.Default
            || options.ImageRefreshMode > MetadataRefreshMode.Default
            || options.ReplaceAllMetadata
            || options.ReplaceAllImages
            || options.RegenerateTrickplay;

    // A look for new and changed files refreshes them no more than a normal scan does, and no more than the caller asked for.
    // Anything beyond that is done by a full scan or by the request for the item.
    private static ScanRefreshOptions GetFileScanOptions(MetadataRefreshOptions options)
        => new()
        {
            MetadataRefreshMode = options.MetadataRefreshMode < MetadataRefreshMode.Default ? options.MetadataRefreshMode : MetadataRefreshMode.Default,
            ImageRefreshMode = options.ImageRefreshMode < MetadataRefreshMode.Default ? options.ImageRefreshMode : MetadataRefreshMode.Default
        };

    private static IEnumerable<ScanRequest> CreateRequests(BaseItem item, MetadataRefreshOptions options, RefreshPriority priority)
    {
        // A refresh of a folder always includes a look for new and deleted files in it.
        if (item is CollectionFolder library)
        {
            var isFull = IncludesMoreThanDefault(options);
            yield return new ScanRequest
            {
                Mode = isFull ? ScanMode.ScanAll : ScanMode.ScanChanged,
                LibraryIds = [library.Id],
                RefreshOptions = isFull ? ScanRefreshOptions.Create(options) : GetFileScanOptions(options),
                Priority = priority
            };

            // There are no media files in collections.
            if (isFull && library.CollectionType == CollectionType.boxsets)
            {
                yield return new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = library.PhysicalFolderIds, RefreshOptions = ScanRefreshOptions.Create(options), Priority = priority };
            }

            yield break;
        }

        var refresh = new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [item.Id], RefreshOptions = ScanRefreshOptions.Create(options), Priority = priority };
        if (item is not Folder || !item.IsFileProtocol)
        {
            yield return refresh;
            yield break;
        }

        // The providers find what is new in the folder with the IDs of the item, so they have to be right by then.
        var search = new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [item.Path], RefreshOptions = GetFileScanOptions(options), Priority = priority };
        var isIdentified = options.SearchResult is null;
        yield return isIdentified ? search : refresh;
        yield return isIdentified ? refresh : search;
    }

    // The scanner finds what is in a library. The library itself only has a name and images.
    private Task RefreshLibraryItemAsync(BaseItem item, MetadataRefreshOptions options, CancellationToken cancellationToken)
        => item is CollectionFolder ? _refresher.Value.RefreshAsync(item, options, cancellationToken) : Task.CompletedTask;
}
