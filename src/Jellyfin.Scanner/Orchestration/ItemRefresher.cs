using System;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Enrichment;
using Jellyfin.Scanner.Orchestration.Modes;
using Jellyfin.Scanner.Persistence;
using Jellyfin.Scanner.Persistence.Planning;
using Jellyfin.Scanner.Persistence.Savers;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration;

/// <summary>
/// Runs Stage 3 and Stage 4 for one item. It does not wait for a scan, because somebody can be waiting to play the item.
/// </summary>
internal sealed class ItemRefresher : IItemRefresher
{
    private readonly ILibraryManager _libraryManager;
    private readonly FileScanScopeFactory _scopes;
    private readonly StoredItemReader _storedItems;
    private readonly EnrichmentRunner _enricher;
    private readonly PlanWriter _writer;
    private readonly MetadataSaveQueue _savers;

    /// <summary>
    /// Initializes a new instance of the <see cref="ItemRefresher"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="scopes">Creates the cache of a scan.</param>
    /// <param name="storedItems">Describes stored items.</param>
    /// <param name="enricher">Stage 3.</param>
    /// <param name="writer">Stage 4.</param>
    /// <param name="savers">Writes metadata files.</param>
    public ItemRefresher(
        ILibraryManager libraryManager,
        FileScanScopeFactory scopes,
        StoredItemReader storedItems,
        EnrichmentRunner enricher,
        PlanWriter writer,
        MetadataSaveQueue savers)
    {
        _libraryManager = libraryManager;
        _scopes = scopes;
        _storedItems = storedItems;
        _enricher = enricher;
        _writer = writer;
        _savers = savers;
    }

    /// <inheritdoc />
    public async Task<ItemUpdateType> RefreshAsync(BaseItem item, MetadataRefreshOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(options);

        var request = new ScanRequest { Mode = ScanMode.MetadataOnly, ItemIds = [item.Id], RefreshOptions = ScanRefreshOptions.Create(options) };
        var libraryIds = _libraryManager.GetCollectionFolders(item).Select(f => f.Id).Where(id => !id.Equals(item.Id)).ToList();
        var libraryId = item is CollectionFolder ? item.Id : libraryIds.FirstOrDefault();
        var libraryOptions = _libraryManager.GetLibraryOptions(item);

        var enriched = await EnrichAsync().ConfigureAwait(false);
        if (!options.ForceSave && enriched?.MetadataChanged != true && enriched?.ImagesChanged != true)
        {
            return ItemUpdateType.None;
        }

        var updateType = enriched?.UpdateType ?? ItemUpdateType.None;
        var reason = updateType & ~ItemUpdateType.None;
        item.DateLastSaved = DateTime.UtcNow;
        PersistenceOperation[] operations =
        [
            new PersistenceOperation
            {
                Kind = PersistenceOperationKind.Update,
                ItemId = item.Id,
                Item = item,

                // Without it, only the item itself is stored, so that a failure does not delete its people.
                Source = enriched,
                ParentId = item.ParentId.Equals(Guid.Empty) ? null : item.ParentId,
                UpdateReason = reason == 0 ? ItemUpdateType.MetadataImport : reason
            }
        ];

        var result = await _writer.WriteAsync(
            new PersistencePlan
            {
                LibraryId = libraryId,
                LibraryIds = libraryIds,
                CorrelationId = request.CorrelationId,
                Operations = operations,
                FollowUpJobs = FollowUpJobs.Create(operations, libraryOptions, request.CorrelationId)
            },
            cancellationToken).ConfigureAwait(false);
        if (result.Error is { } error)
        {
            ExceptionDispatchInfo.Throw(error);
        }

        await _savers.SaveAsync(item.Id, CancellationToken.None).ConfigureAwait(false);
        return updateType;

        async Task<EnrichedItem?> EnrichAsync()
        {
            var scope = _scopes.Create(request.CorrelationId);
            await using (scope.ConfigureAwait(false))
            {
                var root = new LibraryScanRoot { LibraryId = libraryId, Path = item.Path ?? string.Empty, LibraryOptions = libraryOptions };
                return await _enricher.EnrichAsync(
                    _storedItems.Describe(item),
                    new ScanContext(request, root, scope, options.DirectoryService),
                    new EnrichmentOptions
                    {
                        CorrelationId = request.CorrelationId,
                        LibraryOptions = libraryOptions,
                        RefreshOptions = request.RefreshOptions,
                        AllowRemoteProbe = options.EnableRemoteContentProbe
                    },
                    cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
