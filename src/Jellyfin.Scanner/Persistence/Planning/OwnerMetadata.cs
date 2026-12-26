using System;
using System.Linq;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Gives extras what they have in common with their owner, so that queries and parental control treat them like it.
/// </summary>
internal static class OwnerMetadata
{
    /// <summary>
    /// Copies the values.
    /// </summary>
    /// <param name="extra">The extra.</param>
    /// <param name="owner">The owner.</param>
    public static void Copy(PlanItem extra, BaseItem owner)
    {
        var item = extra.Item;
        Set(item.Genres, owner.Genres, v => item.Genres = v);
        Set(item.Studios, owner.Studios, v => item.Studios = v);
        Set(item.ProductionLocations, owner.ProductionLocations, v => item.ProductionLocations = v);
        extra.Set(item.CommunityRating, owner.CommunityRating, v => item.CommunityRating = v);
        extra.Set(item.CriticRating, owner.CriticRating, v => item.CriticRating = v);
        extra.Set(item.Overview, owner.Overview, v => item.Overview = v);
        extra.Set(item.OfficialRating, owner.OfficialRating, v => item.OfficialRating = v);
        extra.Set(item.CustomRating, owner.CustomRating, v => item.CustomRating = v);
        extra.Set(item.ProductionYear, owner.ProductionYear ?? item.ProductionYear, v => item.ProductionYear = v);
        extra.Set(item.PremiereDate, owner.PremiereDate ?? item.PremiereDate, v => item.PremiereDate = v);

        void Set(string[] current, string[] value, Action<string[]> setValue)
        {
            // Items that were saved without studios load with a single empty one.
            if (!current.Where(v => v.Length > 0).SequenceEqual(value.Where(v => v.Length > 0), StringComparer.Ordinal))
            {
                setValue(value);
                extra.IsChanged = true;
            }
        }
    }
}
