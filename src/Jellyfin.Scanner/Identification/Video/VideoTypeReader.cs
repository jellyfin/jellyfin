using System;
using System.IO;
using Jellyfin.Scanner.Identification.Folders;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Identification.Video;

/// <summary>
/// Tells how a video is stored: as a file, the image of a disc or a folder with the content of one.
/// </summary>
internal sealed class VideoTypeReader
{
    private readonly FolderReader _folders;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoTypeReader"/> class.
    /// </summary>
    /// <param name="folders">The folder reader.</param>
    public VideoTypeReader(FolderReader folders)
    {
        _folders = folders;
    }

    /// <summary>
    /// Checks whether a file is the image of a disc.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns><c>true</c> if it is.</returns>
    public static bool IsDiscImage(string path) => Path.GetExtension(path).ToUpperInvariant() is ".ISO" or ".IMG";

    /// <summary>
    /// Checks whether a file only has the address of a video or a song.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool IsShortcut(string path) => string.Equals(Path.GetExtension(path), ".strm", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gets how a video is stored.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="info">What else is known about it.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The type, and what is in the image if it is one and the path tells that. Otherwise the image has to be opened, which is
    /// left to the probe in Stage 3.</returns>
    public (VideoType VideoType, IsoType? IsoType) Read(ScannedFile file, ParsedMediaInfo info, ScanContext context)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(info);

        if (file.IsDirectory)
        {
            return (_folders.GetDiscKind(_folders.Read(file.Path, context), context) == DiscKind.BluRay ? VideoType.BluRay : VideoType.Dvd, null);
        }

        if (string.Equals(info.StubType, "dvd", StringComparison.OrdinalIgnoreCase))
        {
            return (VideoType.Dvd, null);
        }

        if (string.Equals(info.StubType, "bluray", StringComparison.OrdinalIgnoreCase))
        {
            return (VideoType.BluRay, null);
        }

        if (!IsDiscImage(file.Path))
        {
            return (VideoType.VideoFile, null);
        }

        return (VideoType.Iso, file.Path.Contains("dvd", StringComparison.OrdinalIgnoreCase) ? IsoType.Dvd
            : file.Path.Contains("bluray", StringComparison.OrdinalIgnoreCase) ? IsoType.BluRay
            : null);
    }
}
