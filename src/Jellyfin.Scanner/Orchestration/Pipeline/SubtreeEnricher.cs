using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Enrichment;
using Jellyfin.Scanner.Persistence;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Runs Stage 3 for the items of a subtree in the order in which they need each other.
/// </summary>
internal sealed class SubtreeEnricher
{
    private readonly EnrichmentRunner _runner;
    private readonly StoredItemPreloader _preloader;
    private readonly UnreadLists _unreadLists;
    private readonly IFileSystem _fileSystem;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtreeEnricher"/> class.
    /// </summary>
    /// <param name="runner">Runs Stage 3 for one item.</param>
    /// <param name="preloader">Loads what is stored about the items.</param>
    /// <param name="unreadLists">Holds back the lists that cannot be read yet.</param>
    /// <param name="fileSystem">The file system.</param>
    public SubtreeEnricher(EnrichmentRunner runner, StoredItemPreloader preloader, UnreadLists unreadLists, IFileSystem fileSystem)
    {
        _runner = runner;
        _preloader = preloader;
        _unreadLists = unreadLists;
        _fileSystem = fileSystem;
    }

    /// <summary>
    /// Enriches a subtree.
    /// </summary>
    /// <param name="subtree">The subtree.</param>
    /// <param name="run">The scan.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The enriched subtree. A stored item that could not be enriched is left out, so that it stays as it is.</returns>
    public async Task<EnrichedSubtree> EnrichAsync(Subtree subtree, ScanRun run, CancellationToken cancellationToken)
    {
        var startedUtc = DateTime.UtcNow;
        var results = new Dictionary<Guid, EnrichedItem>();

        // Episodes are looked up with the IDs of their series. Albums, artists and folders are summed up from what is in them.
        // Extras copy from their owner.
        var levels = subtree.Parts.SelectMany(p => p.Containers.Concat(p.Items)).GroupBy(GetLevel).OrderBy(g => g.Key);
        foreach (var level in levels)
        {
            await PreloadAsync(level, run, cancellationToken).ConfigureAwait(false);
            var enriched = await Task.WhenAll(level.Select(i => EnrichItemAsync(i, run, cancellationToken))).ConfigureAwait(false);
            foreach (var item in enriched.OfType<EnrichedItem>())
            {
                results[item.Source.Item.Id] = item;
            }
        }

        return new EnrichedSubtree(subtree, subtree.Parts.Select(p => new SubtreePart<EnrichedItem>(GetResults(p.Containers), GetResults(p.Items))).ToList(), startedUtc);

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

    private Task PreloadAsync(IEnumerable<ScanItem> items, ScanRun run, CancellationToken cancellationToken)
        => run.EnrichmentLimit.RunAsync(
            () =>
            {
                _preloader.Load(items.Select(i => i.Source));
                return Task.FromResult(true);
            },
            cancellationToken);

    private async Task<EnrichedItem?> EnrichItemAsync(ScanItem item, ScanRun run, CancellationToken cancellationToken)
    {
        if (_unreadLists.HoldBack(item, run) is { } list)
        {
            return list;
        }

        var result = await run.EnrichmentLimit.RunAsync(
            async () => await _runner.EnrichAsync(item.Source, item.Context, EnrichmentSettings.Create(item, _fileSystem), cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        run.Progress.AddEnriched();
        return result;
    }
}
