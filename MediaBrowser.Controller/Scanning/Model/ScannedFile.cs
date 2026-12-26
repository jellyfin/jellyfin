using System;
using System.Collections.Generic;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// A candidate media file (or media folder, such as a DVD or BluRay structure) found by Stage 1.
/// </summary>
public sealed record ScannedFile
{
    /// <summary>
    /// Gets the absolute path.
    /// </summary>
    public required string Path { get; init; }

    /// <summary>
    /// Gets the ID of the library the file was found in.
    /// </summary>
    public required Guid LibraryId { get; init; }

    /// <summary>
    /// Gets a value indicating whether the path is a folder that represents one media item (DVD, BluRay, and so on).
    /// Always <c>false</c> for removed files, because the database does not record it.
    /// </summary>
    public bool IsDirectory { get; init; }

    /// <summary>
    /// Gets the size in bytes. Zero for folders and for removed files.
    /// </summary>
    public long Size { get; init; }

    /// <summary>
    /// Gets the last modification time, in UTC. Not meaningful for folders.
    /// </summary>
    public DateTime LastModifiedUtc { get; init; }

    /// <summary>
    /// Gets the time at which the file was put where it is, in UTC. Not meaningful for folders. If this or
    /// <see cref="LastModifiedUtc"/> is not set, the next stages ask the file system.
    /// </summary>
    public DateTime CreatedUtc { get; init; }

    /// <summary>
    /// Gets the change relative to the database.
    /// </summary>
    public FileChangeKind ChangeKind { get; init; } = FileChangeKind.New;

    /// <summary>
    /// Gets a value indicating whether the item has to go through Stage 3 although the file is
    /// <see cref="FileChangeKind.Unchanged"/>: its metadata file or images changed, a file next to it that can be a subtitle, an
    /// audio track or lyrics of it was added or deleted, its metadata is too old, or the last attempt to get it failed.
    /// </summary>
    public bool NeedsRefresh { get; init; }

    /// <summary>
    /// Gets the ID of the database item this path matched in the delta, if any.
    /// </summary>
    public Guid? KnownItemId { get; init; }

    /// <summary>
    /// Gets the sidecar files that belong to this file (<c>.nfo</c>, <c>.xml</c>, images, subtitles, lyrics).
    /// </summary>
    public IReadOnlyList<string> SidecarPaths { get; init; } = [];

    /// <summary>
    /// Gets the time at which the newest of the <see cref="SidecarPaths"/> was changed or put there, in UTC.
    /// </summary>
    public DateTime SidecarsLastModifiedUtc { get; init; }

    /// <summary>
    /// Gets the metadata files of the folders this file lies in, such as <c>tvshow.nfo</c> or <c>artist.nfo</c>, nearest
    /// folder first. They describe the containers of the file. Nothing in the library root itself is included.
    /// </summary>
    public IReadOnlyList<string> ContainerMetadataPaths { get; init; } = [];
}
