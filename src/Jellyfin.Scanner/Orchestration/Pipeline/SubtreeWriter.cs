using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Identity;
using Jellyfin.Scanner.Persistence;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// The one place that runs Stage 4. Everything goes through it one after the other, also if several scans run.
/// </summary>
internal sealed class SubtreeWriter : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly PersistenceRunner _runner;
    private readonly IItemRepository _itemRepository;
    private readonly StoredItems _storedItems;
    private readonly VersionPlanner _versions;
    private readonly IItemIdentityService _identities;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtreeWriter"/> class.
    /// </summary>
    /// <param name="runner">Stage 4.</param>
    /// <param name="itemRepository">The item repository.</param>
    /// <param name="storedItems">Reads stored items.</param>
    /// <param name="versions">Knows the versions of the videos.</param>
    /// <param name="identities">Tells which items are the same.</param>
    public SubtreeWriter(PersistenceRunner runner, IItemRepository itemRepository, StoredItems storedItems, VersionPlanner versions, IItemIdentityService identities)
    {
        _runner = runner;
        _itemRepository = itemRepository;
        _storedItems = storedItems;
        _versions = versions;
        _identities = identities;
    }

    /// <summary>
    /// Writes a subtree, completely or not at all.
    /// </summary>
    /// <param name="subtree">The subtree.</param>
    /// <param name="run">The scan, whose totals are updated.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that represents the write.</returns>
    public async Task WriteAsync(EnrichedSubtree subtree, ScanRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subtree);
        ArgumentNullException.ThrowIfNull(run);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (savedItems, queuedJobs) = await WriteInTurnAsync(subtree, run, cancellationToken).ConfigureAwait(false);
            run.Progress.AddPersisted(subtree.Source.ItemCount, savedItems, queuedJobs);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Does what can only be done once all subtrees are written, such as deleting people that nothing refers to any more.
    /// </summary>
    /// <param name="run">The scan, whose totals are updated.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that represents the work.</returns>
    public async Task CompleteAsync(ScanRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var result in await _runner.CompleteAsync(run.Totals, cancellationToken).ConfigureAwait(false))
            {
                AddTotals(result, run);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    // Only a file that the database does not know can be a moved one. A version of a video is not an item of its own yet, so
    // whether it is new only turns out in the plan.
    private static bool CanHaveNewFiles(EnrichedSubtree subtree)
        => subtree.Items.Any(i => i.Source.ExistingItemId is null || i.Item is Video { LocalAlternateVersions.Length: > 0 });

    private static PersistenceInput CreateInput(EnrichedSubtree subtree)
    {
        var source = subtree.Source;
        var outermost = source.Containers.Where(c => c.Source.Containers.Count == 0).ToList();
        return new PersistenceInput
        {
            LibraryId = source.LibraryId,
            SubtreeRoot = outermost.Count == 1 ? outermost[0].Source.Container?.Key : null,
            Containers = subtree.Containers,
            Items = subtree.Items,
            RemovedFiles = source.IsLastOfLibrary ? source.RemovedFiles.GetAll() : [],
            MovableFiles = CanHaveNewFiles(subtree) && !source.IsLastOfLibrary ? source.RemovedFiles.GetAll() : []
        };
    }

    private static void AddTotals(PersistenceResult result, ScanRun run)
    {
        run.Totals = run.Totals with
        {
            ItemsAdded = run.Totals.ItemsAdded + result.Inserted.Count,
            ItemsUpdated = run.Totals.ItemsUpdated + result.Updated.Count,
            ItemsMoved = run.Totals.ItemsMoved + result.Moved.Count,
            ItemsRemoved = run.Totals.ItemsRemoved + result.Deleted.Count,
            ImagesChanged = run.Totals.ImagesChanged || (result.Committed && result.Plan.Operations.Any(o => o.Source?.ImagesChanged == true))
        };
        if (result.Committed)
        {
            // Without people, genres and the like, which have no source.
            run.AddedItems.AddRange(result.Plan.Operations.Where(o => o is { Kind: PersistenceOperationKind.Insert, Source: not null }).Select(o => o.ItemId));
        }
    }

    // It could not even be planned, so which of its new files are moved ones is not known. The removed files whose items one of
    // them can be found to be stay, and are deleted in a later scan if they are still gone.
    private void KeepMoveCandidates(EnrichedSubtree subtree)
    {
        var removedFiles = subtree.Source.RemovedFiles;
        var removedIds = removedFiles.GetAll().Select(f => f.KnownItemId!.Value).ToList();
        if (!CanHaveNewFiles(subtree) || removedIds.Count == 0)
        {
            return;
        }

        IEnumerable<Guid> candidates;
        try
        {
            // Any version can be a new one.
            var state = new PlanState(CreateInput(subtree));
            _versions.AddItems(state);
            var newItems = state.Items.Where(i => i.Container is null && !i.IsPart && i.Source?.Source.ExistingItemId is null).Select(i => i.Item);
            var index = _identities.CreateIndex(newItems, ItemIdentity.FromItem);
            candidates = _storedItems.GetByIds(removedIds).Values.Where(s => index.Find(ItemIdentity.FromItem(s)).Any()).Select(s => s.Id).ToList();
        }
#pragma warning disable CA1031 // If that cannot be found out either, each of them can be one.
        catch (Exception)
#pragma warning restore CA1031
        {
            candidates = removedIds;
        }

        removedFiles.Remove(candidates);
    }

    private static EnrichedSubtree GetPart(EnrichedSubtree subtree, Subtree part)
    {
        var ids = part.Containers.Concat(part.Items).Select(i => i.Source.Item.Id).ToHashSet();
        return new EnrichedSubtree(part, subtree.Containers.Where(IsPart).ToList(), subtree.Items.Where(IsPart).ToList(), subtree.StartedUtc);

        bool IsPart(EnrichedItem item) => ids.Contains(item.Source.Item.Id);
    }

    private async Task<(int SavedItems, int QueuedJobs)> WriteInTurnAsync(EnrichedSubtree subtree, ScanRun run, CancellationToken cancellationToken)
    {
        var input = CreateInput(subtree) with { AddedItems = run.AddedItems };
        if (input.Containers.Count + input.Items.Count + input.RemovedFiles.Count == 0)
        {
            return (0, 0);
        }

        var result = await _runner.RunAsync(input, run.Request, cancellationToken).ConfigureAwait(false);
        if (!result.Committed && subtree.Source.Parts.Count > 0)
        {
            // One of them is broken, and would keep the others out in every scan.
            var (savedItems, queuedJobs) = (0, 0);
            foreach (var part in subtree.Source.Parts)
            {
                var written = await WriteInTurnAsync(GetPart(subtree, part), run, cancellationToken).ConfigureAwait(false);
                savedItems += written.SavedItems;
                queuedJobs += written.QueuedJobs;
            }

            return (savedItems, queuedJobs);
        }

        // Also if it could not be saved. Otherwise the stored item would be deleted at the end, and its user data with it.
        subtree.Source.RemovedFiles.Remove(result.Plan.Operations.Where(o => o.Kind == PersistenceOperationKind.Move).Select(o => o.ItemId));
        if (result.Error is not null && result.Plan.IsEmpty)
        {
            KeepMoveCandidates(subtree);
        }

        AddTotals(result, run);
        await MarkAsCheckedAsync(subtree, result).ConfigureAwait(false);
        return (result.Inserted.Count + result.Updated.Count + result.Moved.Count, result.QueuedJobs);
    }

    // An edited metadata file does not have to change the item. Without a new date it would be read in every scan.
    private async Task MarkAsCheckedAsync(EnrichedSubtree subtree, PersistenceResult result)
    {
        if (!result.Committed)
        {
            return;
        }

        var writtenIds = result.Plan.Operations.Select(o => o.ItemId).ToHashSet();
        var checkedIds = new List<Guid>();
        foreach (var item in subtree.Containers.Concat(subtree.Items))
        {
            if (item.Source.ExistingItemId is { } id && !writtenIds.Contains(id) && item.Item.DateLastRefreshed >= subtree.StartedUtc)
            {
                checkedIds.Add(id);
            }
        }

        if (checkedIds.Count > 0)
        {
            await _itemRepository.UpdateDateLastSavedAsync(checkedIds, subtree.StartedUtc, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
