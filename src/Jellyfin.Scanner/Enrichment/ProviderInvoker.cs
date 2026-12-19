using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Enrichment.Probe;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.Manager;
using MediaBrowser.Providers.MediaInfo;
using MediaBrowser.Providers.Plugins.Tmdb.TV;
using MediaBrowser.Providers.Trickplay;

namespace Jellyfin.Scanner.Enrichment;

/// <summary>
/// Selects the metadata providers of an item and runs them in the order that the library options define.
/// </summary>
internal sealed class ProviderInvoker
{
    private readonly IProviderManager _providerManager;
    private readonly ProviderThrottle _throttle;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProviderInvoker"/> class.
    /// </summary>
    /// <param name="providerManager">The provider manager.</param>
    /// <param name="throttle">The limits of online providers.</param>
    public ProviderInvoker(IProviderManager providerManager, ProviderThrottle throttle)
    {
        _providerManager = providerManager;
        _throttle = throttle;
    }

    /// <summary>
    /// Gets the providers that are enabled for an item.
    /// </summary>
    /// <typeparam name="TItem">The type of the item.</typeparam>
    /// <param name="item">The item.</param>
    /// <param name="options">The enrichment options.</param>
    /// <returns>The providers, in the order they run.</returns>
    public IEnumerable<IMetadataProvider> GetProviders<TItem>(TItem item, EnrichmentOptions options)
        where TItem : BaseItem
        => _providerManager.GetMetadataProviders<TItem>(item, options.LibraryOptions)
            .Where(p => options.RefreshOptions.EnableRemoteProviders || p is not IRemoteMetadataProvider)

            // These write to the database. Trickplay images are made in Stage 5, missing episodes are added after the scan.
            .Where(p => p is not (TrickplayProvider or TmdbMissingEpisodeProvider));

    /// <summary>
    /// Selects the providers that have something to do and runs them.
    /// </summary>
    /// <typeparam name="TItem">The type of the item.</typeparam>
    /// <typeparam name="TLookup">The type of the lookup info of the item.</typeparam>
    /// <param name="merger">Merges the results.</param>
    /// <param name="metadata">The item and its people, both of which are updated.</param>
    /// <param name="probe">The probe of the file.</param>
    /// <param name="run">The state of the enrichment.</param>
    /// <param name="imageProvider">Merges the images that local providers return.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What changed, and how many providers failed.</returns>
    public async Task<RefreshResult> InvokeAsync<TItem, TLookup>(
        MetadataMerger<TItem, TLookup> merger,
        MetadataResult<TItem> metadata,
        MediaProbe probe,
        EnrichmentRun run,
        ItemImageProvider imageProvider,
        CancellationToken cancellationToken)
        where TItem : BaseItem, IHasLookupInfo<TLookup>, new()
        where TLookup : ItemLookupInfo, new()
    {
        var item = metadata.Item;
        var providers = GetProviders(item, run.Options)
            .Select(p => p is ProbeProvider probeProvider ? CreateProbe<TItem>(probeProvider, item, probe, run) : p)
            .OfType<IMetadataProvider>();
        var selected = merger.SelectProviders(item, providers, run.RefreshOptions, run.IsFirstRefresh, run.RequiresRefresh)
            .Select(p => p is IRemoteMetadataProvider<TItem, TLookup> remote && _throttle.IsLimited(p.Name) ? new LimitedMetadataProvider<TItem, TLookup>(remote, _throttle) : p)
            .ToList();

        var result = new RefreshResult { UpdateType = ItemUpdateType.None };
        var searchResult = run.RefreshOptions.SearchResult;
        if (searchResult is not null && item is not (Season or Episode))
        {
            // Providers only add IDs, so a wrong one would stay.
            item.SetProviderIds(searchResult.ProviderIds);
            result.UpdateType |= ItemUpdateType.MetadataImport;
        }

        if ((selected.Count > 0 || run.IsFirstRefresh || run.RequiresRefresh) && item.BeforeMetadataRefresh(run.RefreshOptions.ReplaceAllMetadata))
        {
            result.UpdateType |= ItemUpdateType.MetadataImport;
        }

        if (selected.Count == 0)
        {
            return result;
        }

        var lookup = item.GetLookupInfo();
        if (searchResult is not null)
        {
            SearchResultHelper.Apply(lookup, searchResult);
        }

        var isSavingMetadata = _providerManager.GetMetadataSavers(item, run.Options.LibraryOptions).Any();
        var providerResult = await merger
            .RunProvidersAsync(metadata, lookup, run.RefreshOptions, selected, imageProvider, isSavingMetadata, cancellationToken)
            .ConfigureAwait(false);
        providerResult.UpdateType |= result.UpdateType;
        return providerResult;
    }

    private static ScanProbe<TItem>? CreateProbe<TItem>(ProbeProvider provider, TItem item, MediaProbe probe, EnrichmentRun run)
        where TItem : BaseItem
        => run.Options.AllowMediaProbe && (run.IsFileNewOrChanged || run.IsForced || provider.HasChanged(item, run.Context.DirectoryService))
            ? new ScanProbe<TItem>(provider, probe)
            : null;
}
