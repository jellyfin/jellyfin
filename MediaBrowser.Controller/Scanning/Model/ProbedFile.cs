using System.Collections.Generic;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// What Stage 3 found in another version or an additional part of a video.
/// </summary>
public sealed record ProbedFile
{
    /// <summary>
    /// Gets a video that only has the path of the file and what describes the file itself, such as the runtime and the
    /// resolution, with the size and date that the file had before it was read. Everything else is taken from the video that the
    /// file belongs to.
    /// </summary>
    public required Video Item { get; init; }

    /// <summary>
    /// Gets the media streams, including those of external files.
    /// </summary>
    public IReadOnlyList<MediaStream> MediaStreams { get; init; } = [];

    /// <summary>
    /// Gets the chapters (metadata only, no images).
    /// </summary>
    public IReadOnlyList<ChapterInfo> Chapters { get; init; } = [];

    /// <summary>
    /// Gets the attachments.
    /// </summary>
    public IReadOnlyList<MediaAttachment> Attachments { get; init; } = [];

    /// <summary>
    /// Gets a value indicating whether the file could not be read. Stage 4 then stores it in a way that makes the next scan
    /// try again.
    /// </summary>
    public bool HasFailed { get; init; }
}
