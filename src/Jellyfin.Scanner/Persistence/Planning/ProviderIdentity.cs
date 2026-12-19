using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Tells which provider IDs of an item are about that item. Others are about what it belongs to, such as the album of a track.
/// </summary>
internal static class ProviderIdentity
{
    private static readonly string[] _albumProviders = [nameof(MetadataProvider.MusicBrainzAlbum), nameof(MetadataProvider.AudioDbAlbum)];
    private static readonly string[] _artistProviders = [nameof(MetadataProvider.MusicBrainzArtist), nameof(MetadataProvider.AudioDbArtist)];
    private static readonly string[] _trackProviders = [nameof(MetadataProvider.MusicBrainzTrack)];

    /// <summary>
    /// Gets the provider IDs that identify an item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>The providers, as they are stored, and the IDs.</returns>
    public static IReadOnlyList<(string Provider, string Id)> Get(BaseItem item)
        => item.ExtraType is not null
            ? []
            : item.ProviderIds
                .Where(p => !string.IsNullOrEmpty(p.Value) && IsAbout(item, p.Key))
                .Select(p => (p.Key, p.Value))
                .ToList();

    /// <summary>
    /// Checks whether two items are the same according to a provider.
    /// </summary>
    /// <param name="a">An item.</param>
    /// <param name="b">Another item.</param>
    /// <returns><c>true</c> if they have an ID in common and the same type.</returns>
    public static bool IsSame(BaseItem a, BaseItem b) => a.GetType() == b.GetType() && Get(a).Any(id => Get(b).Any(other => string.Equals(id.Provider, other.Provider, StringComparison.OrdinalIgnoreCase) && string.Equals(id.Id, other.Id, StringComparison.Ordinal)));

    private static bool IsAbout(BaseItem item, string provider)
        => item switch
        {
            MusicAlbum => Contains(_albumProviders, provider),
            MusicArtist => Contains(_artistProviders, provider),
            AudioBook => false, // All files of a book have the IDs of the book.
            Audio => Contains(_trackProviders, provider),
            _ => !string.Equals(provider, nameof(MetadataProvider.TmdbCollection), StringComparison.OrdinalIgnoreCase)
        };

    private static bool Contains(string[] providers, string provider) => providers.Contains(provider, StringComparer.OrdinalIgnoreCase);
}
