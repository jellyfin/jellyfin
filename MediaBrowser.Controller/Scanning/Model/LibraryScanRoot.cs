using System;
using Jellyfin.Data.Enums;
using MediaBrowser.Model.Configuration;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// One physical path of a library, as handed to <see cref="IFileScanProvider"/>s.
/// </summary>
public sealed record LibraryScanRoot
{
    /// <summary>
    /// Gets the ID of the library (the <c>CollectionFolder</c>) this root belongs to.
    /// </summary>
    public required Guid LibraryId { get; init; }

    /// <summary>
    /// Gets the absolute path of the root.
    /// </summary>
    public required string Path { get; init; }

    /// <summary>
    /// Gets the file or folder that the scan is limited to, or <c>null</c> for the whole root. It can be gone, and then so is
    /// everything the database has for it.
    /// </summary>
    public string? StartPath { get; init; }

    /// <summary>
    /// Gets a value indicating whether the subfolders are scanned as well.
    /// </summary>
    public bool IsRecursive { get; init; } = true;

    /// <summary>
    /// Gets what of the root is scanned.
    /// </summary>
    public FolderScope Scope => new(StartPath ?? Path, IsRecursive);

    /// <summary>
    /// Gets the content type configured for the library, if any. Classifiers use it as a hint only.
    /// </summary>
    public CollectionType? CollectionType { get; init; }

    /// <summary>
    /// Gets the ID of the item that stands for the folder, if that is not a plain folder below the root folder of the server. What is directly
    /// in the root is in this item.
    /// </summary>
    public Guid? FolderId { get; init; }

    /// <summary>
    /// Gets a value indicating whether each folder directly in the root is a playlist, whatever its name and content, and nothing else is an
    /// item. This is how the server keeps the playlists of its users.
    /// </summary>
    public bool HasPlaylistFolders => CollectionType == Jellyfin.Data.Enums.CollectionType.playlists;

    /// <summary>
    /// Gets the library options.
    /// </summary>
    public required LibraryOptions LibraryOptions { get; init; }

    /// <summary>
    /// Gets a value indicating whether an image in the library is a photo. Otherwise it belongs to the media next to it.
    /// </summary>
    public bool HasPhotos
        => CollectionType == Jellyfin.Data.Enums.CollectionType.photos
            || (CollectionType == Jellyfin.Data.Enums.CollectionType.homevideos && LibraryOptions.EnablePhotos);
}
