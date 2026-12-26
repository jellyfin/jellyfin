using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.Manager;

namespace Jellyfin.Scanner.Enrichment.Tv;

/// <summary>
/// Enriches seasons. Runs after the series and before the episodes.
/// </summary>
internal sealed class SeasonEnricher : MetadataEnricher<Season, SeasonInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SeasonEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public SeasonEnricher(EnrichmentServices services)
        : base(services)
    {
    }

    /// <inheritdoc />
    protected override IReadOnlyList<BaseItem> GetChildren(Season item, EnrichmentRun run)
        => Combine(run.Source.ExistingItemId is null ? [] : StoredItems.GetEpisodes(run, item), run);

    /// <inheritdoc />
    protected override ItemUpdateType UpdateFromChildren(Season item, IReadOnlyList<BaseItem> children)
        => ChildMetadata.UpdatePremiereDate(item, children);

    /// <inheritdoc />
    protected override ItemUpdateType UpdateDerivedValues(Season item, EnrichmentRun run)
    {
        var changes = base.UpdateDerivedValues(item, run);
        var specialsName = run.Options.LibraryOptions.SeasonZeroDisplayName;
        if (item.IndexNumber == 0
            && !item.IsLocked
            && !item.LockedFields.Contains(MetadataField.Name)
            && !string.Equals(item.Name, specialsName, StringComparison.OrdinalIgnoreCase))
        {
            item.Name = specialsName;
            changes |= ItemUpdateType.MetadataEdit;
        }

        changes |= Update(item.SeriesName, item.FindSeriesName(), v => item.SeriesName = v);
        changes |= Update(item.SeriesPresentationUniqueKey, item.FindSeriesPresentationUniqueKey(), v => item.SeriesPresentationUniqueKey = v);
        changes |= Update(item.SeriesId, item.FindSeriesId(), v => item.SeriesId = v);

        // A season of missing episodes only is virtual. A scan comes across a season because there is a file in it, which is not enriched
        // yet. In a refresh, it can be any season.
        if (item.IsVirtualItem && (!run.IsRefreshOfStoredItem || !string.IsNullOrEmpty(item.Path) || GetChildren(item, run).Any(e => !e.IsVirtualItem)))
        {
            item.IsVirtualItem = false;
            changes |= ItemUpdateType.MetadataImport;
        }

        return changes;
    }
}
