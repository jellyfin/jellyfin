using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace MediaBrowser.Providers.Manager;

/// <summary>
/// Makes providers look for the search result that somebody has chosen.
/// </summary>
public static class SearchResultHelper
{
    /// <summary>
    /// Applies a search result.
    /// </summary>
    /// <param name="lookupInfo">The lookup info that the providers get.</param>
    /// <param name="result">The search result.</param>
    public static void Apply(ItemLookupInfo lookupInfo, RemoteSearchResult result)
    {
        ArgumentNullException.ThrowIfNull(lookupInfo);
        ArgumentNullException.ThrowIfNull(result);

        // Episode and Season do not support Identify, so the search results are the Series'
        switch (lookupInfo)
        {
            case EpisodeInfo episodeInfo:
                episodeInfo.SeriesProviderIds = GetValidProviderIds(result.ProviderIds);
                episodeInfo.ProviderIds.Clear();
                break;
            case SeasonInfo seasonInfo:
                seasonInfo.SeriesProviderIds = GetValidProviderIds(result.ProviderIds);
                seasonInfo.ProviderIds.Clear();
                break;
            default:
                lookupInfo.SetProviderIds(result.ProviderIds);
                lookupInfo.Name = result.Name;
                lookupInfo.Year = result.ProductionYear;
                break;
        }
    }

    private static Dictionary<string, string> GetValidProviderIds(IReadOnlyDictionary<string, string>? providerIds)
    {
        var validProviderIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in providerIds ?? new Dictionary<string, string>())
        {
            if (ProviderIdsExtensions.IsValidProviderId(name, value))
            {
                validProviderIds[name] = value;
            }
        }

        return validProviderIds;
    }
}
