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
    private readonly ExtraOwners _extraOwners;
    private readonly ILogger<EnrichmentRunner> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="EnrichmentRunner"/> class.
    /// </summary>
    /// <param name="enrichers">The enrichers.</param>
    /// <param name="interceptors">The interceptors.</param>
    /// <param name="extraOwners">The links between extras and owners.</param>
    /// <param name="logger">The logger.</param>
    public EnrichmentRunner(
        IEnumerable<IMetadataEnricher> enrichers,
        InterceptorChain<IEnrichmentInterceptor> interceptors,
        ExtraOwners extraOwners,
        ILogger<EnrichmentRunner> logger)
    {
        _enrichers = enrichers.ToList();
        _interceptors = interceptors;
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

        // Items and plugins look up others by ID, such as an episode its series, and the database does not have them until Stage 4.
        context.Scope.AddItems(GetRelatedItems(item, context));
        using var connection = context.Scope.Connect();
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

    // What an item is in, and for a container also itself, because what it is summed up from can ask for it. An extra is not in a container.
    // It has an owner, which is.
    private IEnumerable<BaseItem> GetRelatedItems(IdentifiedItem item, ScanContext context)
    {
        if (item.Candidate?.Containers.FirstOrDefault(c => c.Kind == ContainerKind.ExtrasOwner)?.Path is { } ownerPath)
        {
            return _extraOwners.GetSharedItems(ownerPath, context);
        }

        var parents = item.Containers.Select(c => c.Item);
        return item.IsContainer ? parents.Append(item.Item) : parents;
    }
}
