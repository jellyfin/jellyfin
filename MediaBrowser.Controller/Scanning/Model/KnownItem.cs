using System;
using System.Collections.Generic;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// Where an item is in the library, without its metadata.
/// </summary>
/// <param name="ItemId">The ID of the item.</param>
/// <param name="Type">The full name of its type.</param>
/// <param name="Path">The absolute path, or <c>null</c> if it has none.</param>
/// <param name="ParentId">The ID of its parent, or an empty one.</param>
public sealed record KnownItem(Guid ItemId, string Type, string? Path, Guid ParentId)
{
    /// <summary>
    /// Gets the ID of the item that this one is an extra, a version or a part of, or an empty one.
    /// </summary>
    public Guid OwnerId { get; init; }

    /// <summary>
    /// Gets a value indicating whether the item is another version of a video.
    /// </summary>
    public bool IsVersion { get; init; }

    /// <summary>
    /// Gets the ID of the season of an episode, or an empty one.
    /// </summary>
    public Guid SeasonId { get; init; }

    /// <summary>
    /// Gets a value indicating whether the item has no file, such as a missing episode.
    /// </summary>
    public bool IsVirtualItem { get; init; }

    /// <summary>
    /// Gets a value indicating whether other items can be in it.
    /// </summary>
    public bool IsFolder { get; init; }

    /// <summary>
    /// Gets a value indicating whether the folder that the item is in is about more than the item.
    /// </summary>
    public bool IsInMixedFolder { get; init; }

    /// <summary>
    /// Gets a value indicating whether the item is in the library that was asked for. Always <c>false</c> if none was.
    /// </summary>
    public bool IsInLibrary { get; init; }

    /// <summary>
    /// Gets when the item was added.
    /// </summary>
    public DateTime? DateCreated { get; init; }

    /// <summary>
    /// Gets when the item was refreshed without an error, or <c>null</c> if it never was.
    /// </summary>
    public DateTime? DateLastRefreshedUtc { get; init; }

    /// <summary>
    /// Gets a value indicating whether the user has locked the item.
    /// </summary>
    public bool IsLocked { get; init; }

    /// <summary>
    /// Gets the number, for example of a season.
    /// </summary>
    public int? IndexNumber { get; init; }

    /// <summary>
    /// Gets the name of a folder in the form that names are compared in. <c>null</c> for anything else.
    /// </summary>
    public string? CleanName { get; init; }

    /// <summary>
    /// Gets the provider IDs of a folder. Always empty for anything else.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> ProviderIds { get; init; } = [];
}
