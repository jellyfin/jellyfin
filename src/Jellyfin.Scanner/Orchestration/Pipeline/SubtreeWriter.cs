using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Persistence;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Runs Stage 4 for all scans, one subtree after the other. Only the refresh of a single item does not wait here, see
/// <see cref="ItemRefresher"/>.
/// </summary>
internal sealed class SubtreeWriter : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly PersistenceRunner _runner;
    private readonly SubtreePersister _persister;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtreeWriter"/> class.
    /// </summary>
    /// <param name="runner">Stage 4 at the end of a scan.</param>
    /// <param name="persister">Stage 4 for a subtree.</param>
    public SubtreeWriter(PersistenceRunner runner, SubtreePersister persister)
    {
        _runner = runner;
        _persister = persister;
    }

    /// <summary>
    /// Writes a subtree.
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
            var source = subtree.Source;

            // What Stage 3 added to the cache of the scan for this subtree. Stage 4 can change the IDs.
            var addedIds = source.Parts
                .SelectMany(p => p.Containers.Concat(p.Items))
                .SelectMany(i => i.Source.Containers.Select(c => c.Item.Id).Append(i.Source.Item.Id))
                .ToHashSet();
            var input = new SubtreeInput
            {
                LibraryId = source.LibraryId,
                Parts = subtree.Parts,
                StartedUtc = subtree.StartedUtc,
                RemovedFiles = source.RemovedFiles,
                IsLastOfLibrary = source.IsLastOfLibrary,
                AddedItems = run.AddedItems
            };
            var (savedItems, queuedJobs) = (0, 0);
            await foreach (var result in _persister.WriteAsync(input, run.Request, run.Scope, cancellationToken).ConfigureAwait(false))
            {
                AddTotals(result, run);
                AddOutdatedItems(result, source, run);
                savedItems += result.Inserted.Count + result.Updated.Count + result.Moved.Count;
                queuedJobs += result.QueuedJobs;
            }

            // From now on they are what the database says, which others can change. A folder can also be around the items of other subtrees, but
            // it is stored before them.
            run.Scope.ReleaseItems(addedIds);
            run.Progress.AddPersisted(source.ItemCount, savedItems, queuedJobs);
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
            foreach (var result in await _runner.CompleteAsync(run.Totals, run.Scope, cancellationToken).ConfigureAwait(false))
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

    private static void AddOutdatedItems(PersistenceResult result, Subtree source, ScanRun run)
    {
        if (!result.Committed || result.Plan.OutdatedItems.Count == 0)
        {
            return;
        }

        // Stage 4 has given new ones their final IDs.
        foreach (var item in source.Parts.SelectMany(p => p.Containers.Concat(p.Items)).Where(i => result.Plan.OutdatedItems.Contains(i.Source.Item.Id)))
        {
            run.OutdatedItems.Enqueue(item);
        }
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
    }
}
