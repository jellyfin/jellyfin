using System;
using System.IO;
using DiscUtils.Udf;
using Jellyfin.Scanner.Identification.Folders;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Identification.Video;

/// <summary>
/// Tells how a video is stored: as a file, the image of a disc or a folder with the content of one.
/// </summary>
/// <remarks>
/// Only this stage does that, for each file of a video. The later ones take it over from the result.
/// </remarks>
internal sealed class VideoTypeReader
{
    private readonly FolderReader _folders;
    private readonly Func<string, IsoType?> _readImage;
    private readonly ILogger<VideoTypeReader> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoTypeReader"/> class.
    /// </summary>
    /// <param name="folders">The folder reader.</param>
    /// <param name="logger">The logger.</param>
    public VideoTypeReader(FolderReader folders, ILogger<VideoTypeReader> logger)
        : this(folders, ReadImage, logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoTypeReader"/> class.
    /// </summary>
    /// <param name="folders">The folder reader.</param>
    /// <param name="readImage">Finds out what is in the image of a disc.</param>
    /// <param name="logger">The logger.</param>
    internal VideoTypeReader(FolderReader folders, Func<string, IsoType?> readImage, ILogger<VideoTypeReader> logger)
    {
        _folders = folders;
        _readImage = readImage;
        _logger = logger;
    }

    /// <summary>
    /// Checks whether a file only has the address of a video or a song.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool IsShortcut(string path) => string.Equals(Path.GetExtension(path), ".strm", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gets how a video is stored.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="isDirectory">Whether it is the folder of a disc.</param>
    /// <param name="stubType">The type of the disc that a stub stands for, if it is one.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The type, and what is in the image if it is one.</returns>
    public (VideoType VideoType, IsoType? IsoType) Read(string path, bool isDirectory, string? stubType, ScanContext context)
    {
        if (isDirectory)
        {
            return (_folders.GetDiscKind(_folders.Read(path, context), context) == DiscKind.BluRay ? VideoType.BluRay : VideoType.Dvd, null);
        }

        if (string.Equals(stubType, "dvd", StringComparison.OrdinalIgnoreCase))
        {
            return (VideoType.Dvd, null);
        }

        if (string.Equals(stubType, "bluray", StringComparison.OrdinalIgnoreCase))
        {
            return (VideoType.BluRay, null);
        }

        return IsDiscImage(path) ? (VideoType.Iso, GetIsoType(path)) : (VideoType.VideoFile, null);
    }

    private static bool IsDiscImage(string path) => Path.GetExtension(path).ToUpperInvariant() is ".ISO" or ".IMG";

    // The images of DVDs and of Blu-rays both have an UDF file system.
    private static IsoType? ReadImage(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new UdfReader(stream);
        return
            reader.DirectoryExists("VIDEO_TS") ? IsoType.Dvd :
            reader.DirectoryExists("BDMV") ? IsoType.BluRay :
            null;
    }

    private IsoType? GetIsoType(string path)
    {
        if (path.Contains("dvd", StringComparison.OrdinalIgnoreCase))
        {
            return IsoType.Dvd;
        }

        if (path.Contains("bluray", StringComparison.OrdinalIgnoreCase))
        {
            return IsoType.BluRay;
        }

        try
        {
            return _readImage(path);
        }
#pragma warning disable CA1031 // The library throws all kinds of exceptions if it is something else. The image is a video in any case.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Unable to find out what kind of disc {Path} is", path);
            return null;
        }
    }
}
