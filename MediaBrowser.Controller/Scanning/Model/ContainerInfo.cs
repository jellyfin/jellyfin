using System;
using MediaBrowser.Controller.Entities;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// A container resolved by Stage 2.5 and cached in the <see cref="FileScanScope"/> for the rest of the scan.
/// </summary>
public sealed record ContainerInfo
{
    /// <summary>
    /// Gets the key the container was resolved for.
    /// </summary>
    public required ContainerKey Key { get; init; }

    /// <summary>
    /// Gets the key of the enclosing container, if any (for example the series of a season).
    /// </summary>
    public ContainerKey? ParentKey { get; init; }

    /// <summary>
    /// Gets the detached carrier (<c>Series</c>, <c>Season</c>, <c>MusicAlbum</c>, …).
    /// It is never saved by the stage that built it. For a container the database already has, it holds the stored values
    /// with the current path and parent; otherwise it only holds what the folder and its metadata file say.
    /// </summary>
    public required BaseItem Item { get; init; }

    /// <summary>
    /// Gets the ID of the existing database item this container matched (read-only lookup), or <c>null</c> when it is new.
    /// </summary>
    public Guid? ExistingItemId { get; init; }

    /// <summary>
    /// Gets a value indicating whether the container does not exist in the database yet.
    /// </summary>
    public bool IsNew => ExistingItemId is null;

    /// <summary>
    /// Gets the identity hints read from container-level sidecars (<c>tvshow.nfo</c>, <c>album.nfo</c>, …).
    /// </summary>
    public ParsedMediaInfo Hints { get; init; } = ParsedMediaInfo.Empty;
}
