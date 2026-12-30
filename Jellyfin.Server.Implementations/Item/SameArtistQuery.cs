using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Database.Implementations;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Server.Implementations.Item;

/// <summary>
/// Finds the artist items that stand for the same artist.
/// </summary>
/// <remarks>
/// An artist with a folder in two libraries has an item for each, while a credit links to one of them.
/// </remarks>
internal static class SameArtistQuery
{
    /// <summary>
    /// Maps each artist to the artists of its name that no provider id tells apart from it, itself included.
    /// </summary>
    /// <param name="context">The database context.</param>
    /// <param name="artistIds">The artists to look up.</param>
    /// <param name="artistTypeName">The stored type name of an artist.</param>
    /// <returns>The ids of the same artist, for every id passed in.</returns>
    public static Dictionary<Guid, Guid[]> GetSameArtistIds(JellyfinDbContext context, IReadOnlyList<Guid> artistIds, string artistTypeName)
    {
        var result = artistIds.Distinct().ToDictionary(id => id, id => new[] { id });

        var names = context.BaseItems.AsNoTracking()
            .WhereOneOrMany(artistIds, e => e.Id)
            .Where(e => e.Type == artistTypeName && !string.IsNullOrEmpty(e.CleanName))
            .Select(e => e.CleanName!)
            .Distinct()
            .ToArray();
        if (names.Length == 0)
        {
            return result;
        }

        var namesakes = context.BaseItems.AsNoTracking()
            .Where(e => e.Type == artistTypeName)
            .WhereOneOrMany(names, e => e.CleanName!)
            .Select(e => new { e.Id, e.CleanName })
            .ToArray()
            .GroupBy(e => e.CleanName, e => e.Id, StringComparer.Ordinal)
            .Select(g => g.ToArray())
            .Where(g => g.Length > 1)
            .ToArray();
        if (namesakes.Length == 0)
        {
            return result;
        }

        var providerIds = context.BaseItemProviders.AsNoTracking()
            .WhereOneOrMany(namesakes.SelectMany(g => g).ToArray(), e => e.ItemId)
            .Select(e => new { e.ItemId, e.ProviderId, e.ProviderValue })
            .ToArray()
            .ToLookup(e => e.ItemId, e => (e.ProviderId, e.ProviderValue));

        foreach (var group in namesakes)
        {
            foreach (var id in group.Where(result.ContainsKey))
            {
                result[id] = group.Where(other => other.Equals(id) || !AreDifferent(providerIds[id], providerIds[other])).ToArray();
            }
        }

        return result;
    }

    // One id in common makes them the same, as it does when a credit is matched to its artist.
    private static bool AreDifferent(
        IEnumerable<(string ProviderId, string ProviderValue)> first,
        IEnumerable<(string ProviderId, string ProviderValue)> second)
    {
        var shared = first
            .Join(
                second,
                e => e.ProviderId,
                e => e.ProviderId,
                (a, b) => string.Equals(a.ProviderValue, b.ProviderValue, StringComparison.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return shared.Length > 0 && !shared.Contains(true);
    }
}
