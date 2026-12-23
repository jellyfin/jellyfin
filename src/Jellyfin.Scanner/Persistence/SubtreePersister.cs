using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence;

/// <summary>
/// Stores a subtree in one transaction, or its parts one by one if that fails.
/// </summary>
internal sealed class SubtreePersister
{
    private readonly PersistenceRunner _runner;
    private readonly MoveCandidateFinder _moveCandidates;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtreePersister"/> class.
    /// </summary>
    /// <param name="runner">Plans and writes.</param>
    /// <param name="moveCandidates">Finds what could have been moved.</param>
    public SubtreePersister(PersistenceRunner runner, MoveCandidateFinder moveCandidates)
    {
        _runner = runner;
        _moveCandidates = moveCandidates;
    }

    /// <summary>
    /// Stores a subtree.
    /// </summary>
    /// <param name="subtree">The subtree.</param>
    /// <param name="request">The scan request.</param>
    /// <param name="scope">The cache of the scan.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The outcome of each transaction, as soon as it is known. None if there is nothing to store.</returns>
    public async IAsyncEnumerable<PersistenceResult> WriteAsync(SubtreeInput subtree, ScanRequest request, FileScanScope scope, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subtree);

        var input = CreateInput(subtree);
        if (input.Containers.Count + input.Items.Count + input.RemovedFiles.Count == 0)
        {
            yield break;
        }

        var result = await _runner.RunAsync(input, request, scope, cancellationToken).ConfigureAwait(false);
        if (!result.Committed && subtree.Parts.Count > 1)
        {
            // One of them is broken, and would keep the others out in every scan.
            foreach (var part in subtree.Parts)
            {
                await foreach (var partResult in WriteAsync(subtree with { Parts = [part] }, request, scope, cancellationToken).ConfigureAwait(false))
                {
                    yield return partResult;
                }
            }

            yield break;
        }

        // Also if it could not be saved. Otherwise the stored item would be deleted at the end, and its user data with it.
        subtree.RemovedFiles.Remove(result.Plan.Operations.Where(o => o.Kind == PersistenceOperationKind.Move).Select(o => o.ItemId));

        // It could not even be planned, so which of its new files are moved ones is not known. Those that can be are deleted in a later
        // scan if they are still gone.
        if (result.Error is not null && result.Plan.IsEmpty && CanHaveNewFiles(input))
        {
            subtree.RemovedFiles.Remove(_moveCandidates.Find(input, subtree.RemovedFiles.GetAll()));
        }

        if (result.Committed)
        {
            // Without people, genres and the like, which have no source.
            subtree.AddedItems.AddRange(result.Plan.Operations.Where(o => o is { Kind: PersistenceOperationKind.Insert, Source: not null }).Select(o => o.ItemId));
        }

        yield return result;
    }

    // Only a file that the database does not know can be a moved one. A version of a video is not an item of its own yet, so
    // whether it is new only turns out in the plan.
    private static bool CanHaveNewFiles(PersistenceInput input)
        => input.Items.Any(i => i.Source.ExistingItemId is null || i.Item is Video { LocalAlternateVersions.Length: > 0 });

    private static PersistenceInput CreateInput(SubtreeInput subtree)
    {
        var containers = subtree.Parts.SelectMany(p => p.Containers).ToList();
        var outermost = containers.Where(c => c.Source.Containers.Count == 0).ToList();
        var input = new PersistenceInput
        {
            LibraryId = subtree.LibraryId,
            SubtreeRoot = outermost.Count == 1 ? outermost[0].Source.Container?.Key : null,
            Containers = containers,
            Items = subtree.Parts.SelectMany(p => p.Items).ToList(),
            StartedUtc = subtree.StartedUtc,
            AddedItems = subtree.AddedItems
        };
        return
            subtree.IsLastOfLibrary ? input with { RemovedFiles = subtree.RemovedFiles.GetAll() } :
            CanHaveNewFiles(input) ? input with { MovableFiles = subtree.RemovedFiles.GetAll() } :
            input;
    }
}
