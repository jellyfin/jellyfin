using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// What is known about an item that can tell whether it is the same as another one.
/// </summary>
/// <remarks>
/// It does not have the ID of the item, because that says nothing about what was found on the disk. Nor can two of these be
/// compared directly: A can have a provider ID in common with B, and B the file name with C, without A and C having anything in
/// common.
/// </remarks>
public sealed class ItemIdentity
{
    private static readonly string[] _albumProviders = [nameof(MetadataProvider.MusicBrainzAlbum), nameof(MetadataProvider.AudioDbAlbum)];
    private static readonly string[] _artistProviders = [nameof(MetadataProvider.MusicBrainzArtist), nameof(MetadataProvider.AudioDbArtist)];
    private static readonly string[] _trackProviders = [nameof(MetadataProvider.MusicBrainzTrack)];

    /// <summary>
    /// Gets the full name of the type of the item. Items of different types are never the same.
    /// </summary>
    public required string Type { get; init; }

    /// <summary>
    /// Gets the kind of extra. Different kinds are never the same, and an extra is never the same as another item.
    /// </summary>
    public ExtraType? ExtraType { get; init; }

    /// <summary>
    /// Gets the absolute path, or <c>null</c> if it has none.
    /// </summary>
    public string? Path { get; init; }

    /// <summary>
    /// Gets the name, or <c>null</c> if it is not known.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// Gets the size of the file in bytes, or <c>null</c> if it is not known.
    /// </summary>
    public long? Size { get; init; }

    /// <summary>
    /// Gets when the file was modified last, in UTC, or <c>null</c> if it is not known.
    /// </summary>
    public DateTime? DateModifiedUtc { get; init; }

    /// <summary>
    /// Gets the number of the item, for example of an episode or a season.
    /// </summary>
    public int? IndexNumber { get; init; }

    /// <summary>
    /// Gets the number of what the item is in, for example of the season of an episode.
    /// </summary>
    public int? ParentIndexNumber { get; init; }

    /// <summary>
    /// Gets the provider IDs that are about the item itself. Those of what it belongs to are left out, such as the album ID of a
    /// track, and also those that stand for an unknown one.
    /// </summary>
    public IReadOnlyDictionary<string, string> ProviderIds { get; private init; } = new Dictionary<string, string>();

    /// <summary>
    /// Describes an item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>The identity.</returns>
    public static ItemIdentity FromItem(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var type = item.GetType().FullName!;
        return new ItemIdentity
        {
            Type = type,
            ExtraType = item.ExtraType,
            Path = string.IsNullOrEmpty(item.Path) ? null : item.Path,
            Name = string.IsNullOrEmpty(item.Name) ? null : item.Name,
            Size = item.Size > 0 ? item.Size : null,
            DateModifiedUtc = item.DateModified > DateTime.MinValue ? item.DateModified : null,
            IndexNumber = item.IndexNumber,
            ParentIndexNumber = item.ParentIndexNumber,
            ProviderIds = item.ExtraType is null ? GetOwnIds(type, item.ProviderIds) : new Dictionary<string, string>()
        };
    }

    /// <summary>
    /// Describes a stored item that was not loaded.
    /// </summary>
    /// <param name="item">What is known about the item.</param>
    /// <returns>The identity. Without what is only known of a loaded item, such as the size.</returns>
    public static ItemIdentity FromKnownItem(KnownItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        return new ItemIdentity
        {
            Type = item.Type,
            Path = item.Path,
            IndexNumber = item.IndexNumber,
            ProviderIds = GetOwnIds(item.Type, item.ProviderIds)
        };
    }

    /// <summary>
    /// Checks whether a provider ID stands for something. Some metadata files have 0 for everything that is not known.
    /// </summary>
    /// <param name="id">The ID.</param>
    /// <returns><c>true</c> if it does.</returns>
    internal static bool IsKnownId(string? id) => !string.IsNullOrWhiteSpace(id) && id != "0";

    private static Dictionary<string, string> GetOwnIds(string type, IEnumerable<KeyValuePair<string, string>> providerIds)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (provider, id) in providerIds)
        {
            if (IsKnownId(id) && IsAbout(type, provider))
            {
                result.TryAdd(provider, id);
            }
        }

        return result;
    }

    private static bool IsAbout(string type, string provider)
    {
        // All files of a book have the IDs of the book.
        if (type == typeof(AudioBook).FullName)
        {
            return false;
        }

        return
            type == typeof(MusicAlbum).FullName ? Contains(_albumProviders, provider) :
            type == typeof(MusicArtist).FullName ? Contains(_artistProviders, provider) :
            type == typeof(Audio).FullName ? Contains(_trackProviders, provider) :
            !string.Equals(provider, nameof(MetadataProvider.TmdbCollection), StringComparison.OrdinalIgnoreCase);
    }

    private static bool Contains(string[] providers, string provider) => providers.Contains(provider, StringComparer.OrdinalIgnoreCase);
}
