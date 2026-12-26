using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Persistence.Savers;

/// <summary>
/// Writes metadata files, such as NFO files, for items whose metadata changed. The items wait here, so that writing the
/// files does not hold up the next subtree.
/// </summary>
internal sealed class MetadataSaveQueue
{
    private readonly ILibraryManager _libraryManager;
    private readonly IItemRepository _itemRepository;
    private readonly ILogger<MetadataSaveQueue> _logger;
    private readonly ConcurrentDictionary<Guid, (BaseItem Item, ItemUpdateType Reason)> _waiting = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="MetadataSaveQueue"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager, which runs the savers.</param>
    /// <param name="itemRepository">The item repository.</param>
    /// <param name="logger">The logger.</param>
    public MetadataSaveQueue(ILibraryManager libraryManager, IItemRepository itemRepository, ILogger<MetadataSaveQueue> logger)
    {
        _libraryManager = libraryManager;
        _itemRepository = itemRepository;
        _logger = logger;
    }

    /// <summary>
    /// Adds the items of a committed plan whose metadata or images changed.
    /// </summary>
    /// <param name="plan">The plan.</param>
    public void Enqueue(PersistencePlan plan)
    {
        foreach (var operation in plan.Operations.Where(HasNewMetadata))
        {
            _waiting.AddOrUpdate(
                operation.ItemId,
                _ => (operation.Item!, operation.UpdateReason),
                (_, waiting) => (operation.Item!, waiting.Reason | operation.UpdateReason));
        }

        foreach (var operation in plan.Operations.Where(o => o.Kind == PersistenceOperationKind.Delete))
        {
            _waiting.TryRemove(operation.ItemId, out _);
        }
    }

    /// <summary>
    /// Writes the files of all items that are waiting. Can run while more items are added.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public Task SaveAsync(CancellationToken cancellationToken) => SaveAsync(_waiting.Keys, cancellationToken);

    /// <summary>
    /// Writes the files of one item, if it is waiting.
    /// </summary>
    /// <param name="itemId">The ID of the item.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public Task SaveAsync(Guid itemId, CancellationToken cancellationToken) => SaveAsync([itemId], cancellationToken);

    // The file of a new playlist or box set must not be written before it is read, and that of a guess would settle what the item is
    // in the next scan. What Stage 3 does not know, such as a genre, has no source.
    private static bool HasNewMetadata(PersistenceOperation operation)
        => operation.Kind != PersistenceOperationKind.Delete
            && (operation.Source is { } source
                ? !source.IsUnidentified && (source.MetadataChanged || source.ImagesChanged)
                : operation.Kind == PersistenceOperationKind.Insert);

    private async Task SaveAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        // One that is added again from here on waits for the next call.
        var items = new Dictionary<Guid, (BaseItem Item, ItemUpdateType Reason)>();
        foreach (var id in ids)
        {
            if (_waiting.TryRemove(id, out var item))
            {
                items[id] = item;
            }
        }

        var savedIds = new List<Guid>();
        try
        {
            foreach (var (id, (item, reason)) in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await _libraryManager.RunMetadataSavers(item, reason).ConfigureAwait(false);
                    savedIds.Add(id);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    _logger.LogError(ex, "Error saving the metadata of {Path}", item.Path ?? item.Name);
                }
            }
        }
        finally
        {
            // A metadata file that is older than the item is not read again in the next scan.
            if (savedIds.Count > 0)
            {
                var date = DateTime.UtcNow;
                savedIds.ForEach(id => items[id].Item.DateLastSaved = date);
                await _itemRepository.UpdateDateLastSavedAsync(savedIds, date, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }
}
