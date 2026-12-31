using System;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// What Stage 2 found out about another version or an additional part of a video. The scanned file itself is described by
/// <see cref="ParsedMediaInfo"/>.
/// </summary>
/// <param name="Path">The path.</param>
public sealed record ParsedVideoFile(string Path)
{
    /// <summary>
    /// Gets how the video is stored: as a file, the image of a disc or a folder with the content of one. If no classifier sets it, it is
    /// worked out from the path.
    /// </summary>
    public VideoType? VideoType { get; init; }

    /// <summary>
    /// Gets what kind of disc an image is of, if that is known.
    /// </summary>
    public IsoType? IsoType { get; init; }

    /// <summary>
    /// Gets the 3D format, if any.
    /// </summary>
    public Video3DFormat? Video3DFormat { get; init; }

    /// <summary>
    /// Gets a value indicating whether the file is a stub, which stands for a disc that is not in the library.
    /// </summary>
    public bool IsStub { get; init; }

    /// <summary>
    /// Gets the stub type (for example <c>dvd</c>) for disc stub files.
    /// </summary>
    public string? StubType { get; init; }

    /// <summary>
    /// Gets a value indicating whether the file only has the address of the video. It is worked out from the path.
    /// </summary>
    public bool IsShortcut { get; init; }

    /// <summary>
    /// Gets the size in bytes. Like the dates, it is taken from the listing of the folder.
    /// </summary>
    public long Size { get; init; }

    /// <summary>
    /// Gets the last modification time, in UTC.
    /// </summary>
    public DateTime LastModifiedUtc { get; init; }

    /// <summary>
    /// Gets the time at which the file was put where it is, in UTC. If this or <see cref="LastModifiedUtc"/> is not set, the next
    /// stages ask the file system.
    /// </summary>
    public DateTime CreatedUtc { get; init; }
}
