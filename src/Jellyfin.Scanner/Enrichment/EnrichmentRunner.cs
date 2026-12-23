using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Interception;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Enrichment;

/// <summary>
/// Runs Stage 3 for one item.
/// </summary>
internal sealed class EnrichmentRunner
{
    private readonly IReadOnlyList<IMetadataEnricher> _enrichers;
    private readonly InterceptorChain<IEnrichmentInterceptor> _interceptors;
    private readonly ILibraryManager _libraryManager;
    private readonly ExtraOwners _extraOwners;
    private readonly ILogger<EnrichmentRunner> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="EnrichmentRunner"/> class.
    /// </summary>
    /// <param name="enrichers">The enrichers.</param>
    /// <param name="interceptors">The interceptors.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="extraOwners">The links between extras and owners.</param>
    /// <param name="logger">The logger.</param>
    public EnrichmentRunner(
        IEnumerable<IMetadataEnricher> enrichers,
        InterceptorChain<IEnrichmentInterceptor> interceptors,
        ILibraryManager libraryManager,
        ExtraOwners extraOwners,
        ILogger<EnrichmentRunner> logger)
    {
        _enrichers = enrichers.ToList();
        _interceptors = interceptors;
        _libraryManager = libraryManager;
        _extraOwners = extraOwners;
        _logger = logger;
    }

    /// <summary>
    /// Enriches an item with the last enricher that handles it, which is the one of a plugin if there is one.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="options">The options.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>
    /// The enriched item. If that failed, a new item is returned as it was found, so that it is at least in the library, and is
    /// tried again in the next scan. For a stored item, <c>null</c> is returned, because that would replace what is stored.
    /// </returns>
    public async ValueTask<EnrichedItem?> EnrichAsync(IdentifiedItem item, ScanContext context, EnrichmentOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);

        var result = await TryEnrichAsync(item, context, options, cancellationToken).ConfigureAwait(false);
        if (result is not null)
        {
            result = await _interceptors.ChangeAsync(result, async (i, r) => await i.InterceptAsync(r, context, options, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false) ?? result;
            context.Scope.AddEnrichedItem(result);
        }

        return result;
    }

    private async ValueTask<EnrichedItem?> TryEnrichAsync(IdentifiedItem item, ScanContext context, EnrichmentOptions options, CancellationToken cancellationToken)
    {
        try
        {
            RegisterParents(item, context);
            if (_enrichers.LastOrDefault(e => e.CanEnrich(item)) is { } enricher)
            {
                return await enricher.EnrichAsync(item, context, options, cancellationToken).ConfigureAwait(false);
            }

            _logger.LogWarning("Nothing can enrich {Type} {Path}", item.Item.GetType().Name, item.Item.Path ?? item.Item.Name);
        }
#pragma warning disable CA1031 // A single broken item or plugin must not stop the scan.
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Unable to enrich {Path}", item.Item.Path ?? item.Item.Name);
        }

        return item.ExistingItemId is null
            ? new EnrichedItem { Source = item, Item = item.Item, MetadataChanged = true }
            : null;
    }

    /// <summary>
    /// Puts the parents of an item in the cache of the library manager. Items and plugins look them up by ID, such as the
    /// series of an episode, and the database does not have them until Stage 4. This is done again for every item, because
    /// the cache drops what was not used for a while.
    /// </summary>
    private void RegisterParents(IdentifiedItem item, ScanContext context)
    {
        var ownerPath = item.Candidate?.Containers.FirstOrDefault(c => c.Kind == ContainerKind.ExtrasOwner)?.Path;
        IEnumerable<BaseItem> parents = ownerPath is null
            ? item.Containers.Select(c => c.Item)
            : _extraOwners.GetCachedItems(ownerPath, context);
        foreach (var parent in parents)
        {
            _libraryManager.RegisterItem(parent);
        }
    }
}
