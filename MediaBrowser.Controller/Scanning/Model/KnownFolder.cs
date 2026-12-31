using System;
using System.Collections.Generic;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// What the database knows about a container, such as a series or an album.
/// </summary>
/// <param name="ItemId">The ID of the item.</param>
/// <param name="Path">The absolute path, or <c>null</c> if it has no folder.</param>
public sealed record KnownFolder(Guid ItemId, string? Path)
{
    /// <summary>
    /// Gets when the metadata was stored last, in UTC.
    /// </summary>
    public DateTime DateLastSavedUtc { get; init; }

    /// <summary>
    /// Gets when the metadata was refreshed without an error, in UTC, or <c>null</c> if it never was.
    /// </summary>
    public DateTime? DateLastRefreshedUtc { get; init; }

    /// <summary>
    /// Gets the local images.
    /// </summary>
    public IReadOnlyList<string> ImagePaths { get; init; } = [];
}
