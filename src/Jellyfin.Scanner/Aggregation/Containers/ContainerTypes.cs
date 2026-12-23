using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation.Containers;

/// <summary>
/// Which type the item of a container has.
/// </summary>
internal static class ContainerTypes
{
    private static readonly Dictionary<ContainerKind, Type> _types = new()
    {
        [ContainerKind.Series] = typeof(Series),
        [ContainerKind.Season] = typeof(Season),
        [ContainerKind.MusicArtist] = typeof(MusicArtist),
        [ContainerKind.MusicAlbum] = typeof(MusicAlbum),
        [ContainerKind.BoxSet] = typeof(BoxSet),
        [ContainerKind.PhotoAlbum] = typeof(PhotoAlbum),
        [ContainerKind.AudioBook] = typeof(AudioBook),
        [ContainerKind.Folder] = typeof(Folder)
    };

    private static readonly Dictionary<string, ContainerKind> _kinds = _types.ToDictionary(t => t.Value.FullName!, t => t.Key, StringComparer.Ordinal);

    /// <summary>
    /// Gets all types.
    /// </summary>
    public static IReadOnlyCollection<Type> All => _types.Values;

    /// <summary>
    /// Gets the kind of a container.
    /// </summary>
    /// <param name="typeName">The full name of the type of its item.</param>
    /// <returns>The kind. Whatever is not known is a plain folder.</returns>
    public static ContainerKind GetKind(string typeName) => _kinds.GetValueOrDefault(typeName, ContainerKind.Folder);
}
