using System;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Aggregation;

/// <summary>
/// Puts what Stage 2 found out about another version or an additional part of a video into the item for that file.
/// </summary>
/// <remarks>
/// These items are only made in Stages 3 and 4, because they are not found as files of their own.
/// </remarks>
internal static class OtherVideoFile
{
    /// <summary>
    /// Sets how the file is stored.
    /// </summary>
    /// <param name="video">The item for the file, with its path.</param>
    /// <param name="primary">The video that it belongs to.</param>
    /// <param name="stored">The item as it is stored, if it is. If the scan did not look at the file, for example in a refresh of the
    /// metadata, everything is taken from there.</param>
    /// <returns><c>true</c> if anything about <paramref name="video"/> is different now.</returns>
    public static bool SetKind(Video video, IdentifiedItem primary, Video? stored)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentNullException.ThrowIfNull(primary);

        var previous = GetKind(video);
        if (primary.Candidate?.Info.OtherFiles.FirstOrDefault(f => string.Equals(f.Path, video.Path, StringComparison.Ordinal)) is { } found)
        {
            // The probe can find out the last two as well.
            video.VideoType = found.VideoType ?? VideoType.VideoFile;
            video.IsPlaceHolder = found.IsStub;
            video.IsShortcut = found.IsShortcut;
            video.IsoType = found.IsoType ?? stored?.IsoType;
            video.Video3DFormat = found.Video3DFormat ?? stored?.Video3DFormat;
        }
        else if (stored is not null)
        {
            (video.VideoType, video.IsPlaceHolder, video.IsShortcut, video.IsoType, video.Video3DFormat) = GetKind(stored);
        }

        return previous != GetKind(video);
    }

    private static (VideoType VideoType, bool IsPlaceHolder, bool IsShortcut, IsoType? IsoType, Video3DFormat? Video3DFormat) GetKind(Video video)
        => (video.VideoType, video.IsPlaceHolder, video.IsShortcut, video.IsoType, video.Video3DFormat);
}
