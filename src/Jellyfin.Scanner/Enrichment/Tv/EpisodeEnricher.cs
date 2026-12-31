using System.Linq;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Enrichment.Tv;

/// <summary>
/// Enriches episodes. Runs after the series and the season, whose IDs online providers need.
/// </summary>
internal sealed class EpisodeEnricher : MetadataEnricher<Episode, EpisodeInfo>
{
    private readonly ILogger _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="EpisodeEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public EpisodeEnricher(EnrichmentServices services)
        : base(services)
    {
        _logger = services.Logger;
    }

    /// <inheritdoc />
    protected override ItemUpdateType UpdateDerivedValues(Episode item, EnrichmentRun run)
    {
        var changes = base.UpdateDerivedValues(item, run);

        // Neither describes a range of episodes.
        if (item.IndexNumberEnd < item.IndexNumber || (item.IndexNumberEnd.HasValue && !item.IndexNumber.HasValue))
        {
            _logger.LogWarning("Discarding the end {End} of the episode range starting at {Start} for {Path}", item.IndexNumberEnd, item.IndexNumber, item.Path);
            item.IndexNumberEnd = null;
            changes |= ItemUpdateType.MetadataImport;
        }

        // Without a folder of their own, neither the series nor the season is a parent of the episode, and new ones cannot be found
        // by name or number.
        var containers = run.Source.Containers.Select(c => c.Item).ToList();
        var series = containers.OfType<Series>().FirstOrDefault();
        changes |= Update(item.SeriesId, series?.Id ?? item.FindSeriesId(), v => item.SeriesId = v);

        var season = containers.OfType<Season>().FirstOrDefault();
        changes |= Update(item.SeasonId, season?.Id ?? item.FindSeasonId(), v => item.SeasonId = v);

        changes |= Update(item.SeriesName, item.FindSeriesName(), v => item.SeriesName = v);
        changes |= Update(item.SeasonName, item.FindSeasonName(), v => item.SeasonName = v);
        changes |= Update(item.SeriesPresentationUniqueKey, item.FindSeriesPresentationUniqueKey(), v => item.SeriesPresentationUniqueKey = v);
        return changes;
    }

    /// <inheritdoc />
    protected override void MergeData(MetadataResult<Episode> source, MetadataResult<Episode> target, MetadataField[] lockedFields, bool replaceData, bool mergeMetadataSettings)
    {
        base.MergeData(source, target, lockedFields, replaceData, mergeMetadataSettings);

        var sourceItem = source.Item;
        var targetItem = target.Item;

        if (replaceData || !targetItem.AirsBeforeSeasonNumber.HasValue)
        {
            targetItem.AirsBeforeSeasonNumber = sourceItem.AirsBeforeSeasonNumber;
        }

        if (replaceData || !targetItem.AirsAfterSeasonNumber.HasValue)
        {
            targetItem.AirsAfterSeasonNumber = sourceItem.AirsAfterSeasonNumber;
        }

        if (replaceData || !targetItem.AirsBeforeEpisodeNumber.HasValue)
        {
            targetItem.AirsBeforeEpisodeNumber = sourceItem.AirsBeforeEpisodeNumber;
        }

        if (replaceData || !targetItem.IndexNumberEnd.HasValue)
        {
            targetItem.IndexNumberEnd = sourceItem.IndexNumberEnd;
        }

        // The season number is already set from the path, so a provider that names one has to be able to correct it. What was
        // stored before must not overrule the provider, though.
        if (mergeMetadataSettings && sourceItem.ParentIndexNumber.HasValue)
        {
            targetItem.ParentIndexNumber = sourceItem.ParentIndexNumber;
        }
    }
}
