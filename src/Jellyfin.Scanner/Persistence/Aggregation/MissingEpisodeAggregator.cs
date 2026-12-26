using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Persistence.Aggregation;

/// <summary>
/// Deletes the placeholder of a missing episode once there is a file for it. Placeholders are added by metadata plugins.
/// </summary>
internal sealed class MissingEpisodeAggregator : IScanAggregator
{
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<MissingEpisodeAggregator> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="MissingEpisodeAggregator"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="logger">The logger.</param>
    public MissingEpisodeAggregator(ILibraryManager libraryManager, ILogger<MissingEpisodeAggregator> logger)
    {
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Missing episodes";

    /// <inheritdoc />
    public int Order => -20;

    /// <summary>
    /// Finds the placeholders that are not needed any more.
    /// </summary>
    /// <param name="missing">The placeholders of a series.</param>
    /// <param name="present">The episodes of the series that have a file.</param>
    /// <returns>The placeholders to delete.</returns>
    public static IEnumerable<Episode> FindObsolete(IEnumerable<Episode> missing, IReadOnlyCollection<Episode> present)
    {
        // Across the whole series: aired, DVD and absolute orders do not agree on the season of an episode, nor on its number.
        // So the keys are without the numbers, unlike those that tell whether a file was moved.
        var presentIds = present
            .SelectMany(GetIds)
            .GroupBy(id => id)

            // An ID that several episodes have is that of the series, or stands for an unknown one.
            .Where(g => g.Count() == 1)
            .Select(g => g.Key)
            .ToHashSet();
        return missing.Where(m =>
            m.IndexNumber is not { } number
            || present.Any(e => e.ParentIndexNumber == m.ParentIndexNumber && e.ContainsEpisodeNumber(number))
            || GetIds(m).Any(presentIds.Contains));

        static IEnumerable<IdentityKey> GetIds(Episode episode) => ItemIdentity.FromItem(episode).ProviderIds.Select(p => IdentityKey.FromProviderId(p.Key, p.Value));
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PersistenceOperation>> AggregateSubtreeAsync(PersistencePlan plan, ScanRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);

        // A new series has no placeholders yet.
        var saved = plan.Operations.Where(o => o.Kind != PersistenceOperationKind.Delete).ToList();
        var newIds = saved.Where(o => o.Kind == PersistenceOperationKind.Insert).Select(o => o.ItemId).ToHashSet();
        var episodes = saved.Select(o => o.Item).OfType<Episode>().Where(e => !e.IsVirtualItem).ToList();
        var seriesIds = episodes.Select(e => e.SeriesId).Where(id => !id.Equals(Guid.Empty) && !newIds.Contains(id)).Distinct().ToArray();
        if (seriesIds.Length == 0 || GetEpisodes(seriesIds, true) is not { Count: > 0 } missing)
        {
            return ValueTask.FromResult<IReadOnlyList<PersistenceOperation>>([]);
        }

        // As they are after the plan.
        var plannedIds = plan.Operations.Select(o => o.ItemId).ToHashSet();
        var present = GetEpisodes(seriesIds, false).Where(e => !plannedIds.Contains(e.Id)).Concat(episodes).ToLookup(e => e.SeriesId);
        var operations = new List<PersistenceOperation>();
        foreach (var series in missing.Where(e => !plannedIds.Contains(e.Id)).GroupBy(e => e.SeriesId))
        {
            foreach (var episode in FindObsolete(series, present[series.Key].ToList()))
            {
                _logger.LogInformation("Deleting missing episode {Name} of {Series}, which is there now", episode.Name, episode.SeriesName);
                operations.Add(new PersistenceOperation
                {
                    Kind = PersistenceOperationKind.Delete,
                    ItemId = episode.Id,
                    Item = episode,
                    ParentId = episode.ParentId.Equals(Guid.Empty) ? null : episode.ParentId
                });
            }
        }

        return ValueTask.FromResult<IReadOnlyList<PersistenceOperation>>(operations);
    }

    /// <inheritdoc />
    public ValueTask<PersistencePlan?> CompleteScanAsync(ScanResult result, CancellationToken cancellationToken) => ValueTask.FromResult<PersistencePlan?>(null);

    private List<Episode> GetEpisodes(Guid[] seriesIds, bool isMissing)
        => _libraryManager
            .GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Episode],
                AncestorIds = seriesIds,
                Recursive = true,
                IsVirtualItem = isMissing,
                GroupByPresentationUniqueKey = false,
                DtoOptions = new DtoOptions(true)
            })
            .OfType<Episode>()
            .ToList();
}
