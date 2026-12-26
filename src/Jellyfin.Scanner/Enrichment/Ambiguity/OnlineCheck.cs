using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions;
using Jellyfin.Scanner.Aggregation;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Enrichment.Ambiguity;

/// <summary>
/// Asks the online providers of the library whether there is a movie or a series with the name.
/// </summary>
internal sealed class OnlineCheck : IAmbiguityCheck
{
    private const double Evidence = 0.5;

    // The files of a series all ask for the same one, and so can those of other libraries with the same provider and language.
    private readonly ConditionalWeakTable<FileScanScope, ConcurrentDictionary<SearchKey, Task<bool>>> _answers = new();
    private readonly ProviderInvoker _providers;
    private readonly ProviderThrottle _throttle;
    private readonly CarrierInitializer _initializer;
    private readonly ILogger<OnlineCheck> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="OnlineCheck"/> class.
    /// </summary>
    /// <param name="providers">Selects the providers.</param>
    /// <param name="throttle">The limits of online providers.</param>
    /// <param name="initializer">The carrier initializer.</param>
    /// <param name="logger">The logger.</param>
    public OnlineCheck(ProviderInvoker providers, ProviderThrottle throttle, CarrierInitializer initializer, ILogger<OnlineCheck> logger)
    {
        _providers = providers;
        _throttle = throttle;
        _initializer = initializer;
        _logger = logger;
    }

    /// <inheritdoc />
    public async ValueTask<double> GetEvidenceAsync(
        ScannedFile file,
        IdentificationCandidate candidate,
        ScanContext context,
        EnrichmentOptions options,
        CancellationToken cancellationToken)
    {
        var info = candidate.Info;
        var exists = candidate.Kind switch
        {
            MediaKind.Movie => await ExistsAsync<Movie, MovieInfo>(file, info.Name, info.Year, context, options, cancellationToken).ConfigureAwait(false),
            MediaKind.Episode => await ExistsAsync<Series, SeriesInfo>(file, info.SeriesName, null, context, options, cancellationToken).ConfigureAwait(false),
            _ => false
        };
        return exists ? Evidence : 0;
    }

    private static bool IsMatch(RemoteSearchResult result, string name, int? year)
        => string.Equals(Normalize(result.Name), Normalize(name), StringComparison.OrdinalIgnoreCase)

            // Databases disagree about the year by one, depending on the country.
            && (year is null || result.ProductionYear is null || Math.Abs(year.Value - result.ProductionYear.Value) <= 1);

    private static string Normalize(string? name)
        => string.Concat((name ?? string.Empty).RemoveDiacritics().Where(char.IsLetterOrDigit));

    private async Task<bool> ExistsAsync<TItem, TLookup>(
        ScannedFile file,
        string? name,
        int? year,
        ScanContext context,
        EnrichmentOptions options,
        CancellationToken cancellationToken)
        where TItem : BaseItem, IHasLookupInfo<TLookup>, new()
        where TLookup : ItemLookupInfo, new()
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        // Each library asks its own providers, in its own language.
        var item = new TItem { Path = file.Path, Name = name, ProductionYear = year };
        _initializer.SetParent(item, null, context);
        var lookup = item.GetLookupInfo();
        var answers = _answers.GetOrCreateValue(context.Scope);
        foreach (var provider in _providers.GetProviders(item, options).OfType<IRemoteMetadataProvider<TItem, TLookup>>())
        {
            var key = new SearchKey(provider.GetType(), typeof(TItem), name, year, lookup.MetadataLanguage, lookup.MetadataCountryCode);
            if (await answers.GetOrAdd(key, _ => SearchAsync(provider, lookup, name, year, cancellationToken)).ConfigureAwait(false))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<bool> SearchAsync<TItem, TLookup>(
        IRemoteMetadataProvider<TItem, TLookup> provider,
        TLookup lookup,
        string name,
        int? year,
        CancellationToken cancellationToken)
        where TItem : BaseItem, IHasLookupInfo<TLookup>
        where TLookup : ItemLookupInfo, new()
    {
        try
        {
            var results = await _throttle
                .RunAsync(provider.Name, () => provider.GetSearchResults(lookup, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            return results.Any(r => IsMatch(r, name, year));
        }
#pragma warning disable CA1031 // A provider that is down or broken must not stop the scan.
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            // Not asked again in this scan.
            _logger.LogError(ex, "{Provider} failed to search for {Name}", provider.Name, name);
            return false;
        }
    }

    /// <summary>
    /// What a provider is asked. The path of the file is not part of it: the answer is the same for every file with the name.
    /// </summary>
    private readonly record struct SearchKey(Type Provider, Type Item, string Name, int? Year, string? Language, string? Country);
}
