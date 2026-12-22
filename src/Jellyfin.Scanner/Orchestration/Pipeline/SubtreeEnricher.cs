using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Enrichment;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Runs Stage 3 for the items of a subtree in the order in which they need each other.
/// </summary>
internal sealed class SubtreeEnricher
{
    private readonly EnrichmentRunner _runner;
    private readonly SubtreePreloader _preloader;
    private readonly UnreadLists _unreadLists;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtreeEnricher"/> class.
    /// </summary>
    /// <param name="runner">Runs Stage 3 for one item.</param>
    /// <param name="preloader">Loads what is stored about the items.</param>
    /// <param name="unreadLists">Holds back the lists that cannot be read yet.</param>
    public SubtreeEnricher(EnrichmentRunner runner, SubtreePreloader preloader, UnreadLists unreadLists)
    {
        _runner = runner;
        _preloader = preloader;
        _unreadLists = unreadLists;
    }

    /// <summary>
    /// Enriches a subtree.
    /// </summary>
    /// <param name="subtree">The subtree.</param>
    /// <param name="run">The scan.</param>
    /// <param name="limit">Limits how many items the scan works on at once, in all its subtrees.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The enriched subtree. A stored item that could not be enriched is left out, so that it stays as it is.</returns>
    public async Task<EnrichedSubtree> EnrichAsync(Subtree subtree, ScanRun run, SemaphoreSlim limit, CancellationToken cancellationToken)
    {
        var startedUtc = DateTime.UtcNow;
        var results = new Dictionary<Guid, EnrichedItem>();

        // Episodes are looked up with the IDs of their series. Albums, artists and folders are summed up from what is in them.
        // Extras copy from their owner.
        var levels = subtree.Containers.Concat(subtree.Items).GroupBy(GetLevel).OrderBy(g => g.Key);
        foreach (var level in levels)
        {
            await PreloadAsync(level, limit, cancellationToken).ConfigureAwait(false);
            var enriched = await Task.WhenAll(level.Select(i => EnrichItemAsync(i, run, limit, cancellationToken))).ConfigureAwait(false);
            foreach (var item in enriched.OfType<EnrichedItem>())
            {
                results[item.Source.Item.Id] = item;
            }
        }

        return new EnrichedSubtree(subtree, GetResults(subtree.Containers), GetResults(subtree.Items), startedUtc);

        List<EnrichedItem> GetResults(IEnumerable<ScanItem> items)
            => items.Select(i => results.GetValueOrDefault(i.Source.Item.Id)).OfType<EnrichedItem>().ToList();
    }

    private static (int Step, int Depth) GetLevel(ScanItem item)
        => item.Source switch
        {
            { Container.Key.Kind: ContainerKind.Series } => (0, 0),
            { Container.Key.Kind: ContainerKind.Season } => (1, 0),
            { IsContainer: true } => (4, -item.Source.Containers.Count),
            { Item.ExtraType: not null } => (3, 0),
            _ => (2, 0)
        };

    private async Task PreloadAsync(IEnumerable<ScanItem> items, SemaphoreSlim limit, CancellationToken cancellationToken)
    {
        await limit.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() => _preloader.Load(items), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            limit.Release();
        }
    }

    private async Task<EnrichedItem?> EnrichItemAsync(ScanItem item, ScanRun run, SemaphoreSlim limit, CancellationToken cancellationToken)
    {
        if (_unreadLists.HoldBack(item, run) is { } list)
        {
            return list;
        }

        await limit.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A provider can do all its work before it returns.
            var result = await Task.Run(
                async () => await _runner.EnrichAsync(item.Source, item.Context, EnrichmentSettings.Create(item.Context), cancellationToken).ConfigureAwait(false),
                cancellationToken).ConfigureAwait(false);
            run.Progress.AddEnriched();
            return result;
        }
        finally
        {
            limit.Release();
        }
    }
}
