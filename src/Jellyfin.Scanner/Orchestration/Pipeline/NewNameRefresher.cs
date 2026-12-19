using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Gets metadata and images for new genres, studios, and artists that only tracks name. The aggregators of Stage 4 only store
/// their names.
/// </summary>
/// <remarks>
/// It runs after everything else is stored, because the image of a genre is made from those of its items. People are not
/// included: they get an image with their credits, and everything else from a scheduled task.
/// </remarks>
internal sealed class NewNameRefresher
{
    private static readonly BaseItemKind[] _types = [BaseItemKind.Genre, BaseItemKind.MusicGenre, BaseItemKind.Studio, BaseItemKind.MusicArtist];

    private readonly IItemRepository _itemRepository;
    private readonly ILibraryManager _libraryManager;
    private readonly IItemRefresher _refresher;
    private readonly ILogger<NewNameRefresher> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="NewNameRefresher"/> class.
    /// </summary>
    /// <param name="itemRepository">The item repository.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="refresher">Refreshes the items.</param>
    /// <param name="logger">The logger.</param>
    public NewNameRefresher(IItemRepository itemRepository, ILibraryManager libraryManager, IItemRefresher refresher, ILogger<NewNameRefresher> logger)
    {
        _itemRepository = itemRepository;
        _libraryManager = libraryManager;
        _refresher = refresher;
        _logger = logger;
    }

    /// <summary>
    /// Refreshes the items that never were. Those that fail are tried again after the next scan.
    /// </summary>
    /// <param name="directoryService">The directory service of the scan.</param>
    /// <param name="progress">The progress, from 0 to 100.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task RunAsync(IDirectoryService directoryService, IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);

        IReadOnlyList<Guid> ids = await _itemRepository.GetNeverRefreshedNamesAsync(_types, cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < ids.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_libraryManager.GetItemById(ids[i]) is { } item)
            {
                try
                {
                    await _refresher.RefreshAsync(item, new MetadataRefreshOptions(directoryService), cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
#pragma warning disable CA1031 // One that fails does not keep the others from getting their metadata.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    _logger.LogError(ex, "Error refreshing {Type} {Name}", item.GetType().Name, item.Name);
                }
            }

            progress.Report(100d * (i + 1) / ids.Count);
        }

        if (ids.Count > 0)
        {
            _logger.LogInformation("Looked for metadata of {Count} new genres, studios and artists", ids.Count);
        }
    }
}
