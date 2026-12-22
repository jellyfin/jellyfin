using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.MediaInfo;

namespace Jellyfin.Scanner.Enrichment.Probe;

/// <summary>
/// Collects what probing a file finds, for Stage 4 to store.
/// </summary>
internal sealed class MediaProbe : IProbeResultSink
{
    /// <summary>
    /// Gets a value indicating whether the file was probed.
    /// </summary>
    public bool WasProbed { get; private set; }

    /// <summary>
    /// Gets the media streams, including those of external files.
    /// </summary>
    public IReadOnlyList<MediaStream> MediaStreams { get; private set; } = [];

    /// <summary>
    /// Gets the attachments.
    /// </summary>
    public IReadOnlyList<MediaAttachment> Attachments { get; private set; } = [];

    /// <summary>
    /// Gets the chapters. Those that start after the end of the file are left out.
    /// </summary>
    public IReadOnlyList<ChapterInfo> Chapters { get; private set; } = [];

    /// <summary>
    /// Gets the people named in the tags of the file, or <c>null</c> if it has none that should be used.
    /// </summary>
    public IReadOnlyList<PersonInfo>? People { get; private set; }

    /// <summary>
    /// Gets a value indicating whether missing subtitles are downloaded. That is a job of Stage 5.
    /// </summary>
    public bool DownloadSubtitles => false;

    /// <inheritdoc />
    public void SetMediaStreams(BaseItem item, IReadOnlyList<MediaStream> streams, CancellationToken cancellationToken)
    {
        WasProbed = true;
        MediaStreams = streams;
    }

    /// <inheritdoc />
    public void SetMediaAttachments(BaseItem item, IReadOnlyList<MediaAttachment> attachments, CancellationToken cancellationToken)
        => Attachments = attachments;

    /// <inheritdoc />
    public Task SetChaptersAsync(BaseItem item, IReadOnlyList<ChapterInfo> chapters, IDirectoryService directoryService, bool extractImages, CancellationToken cancellationToken)
    {
        // Some files have chapters after their end.
        Chapters = chapters.Where(c => c.StartPositionTicks < item.RunTimeTicks).ToList();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void SetPeople(BaseItem item, IReadOnlyList<PersonInfo> people) => People = people;
}
