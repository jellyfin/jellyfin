using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Providers.MediaInfo;

/// <summary>
/// Receives what probing a media file finds, apart from the values that are set on the item itself.
/// </summary>
public interface IProbeResultSink
{
    /// <summary>
    /// Gets a value indicating whether missing subtitles are downloaded while probing.
    /// </summary>
    bool DownloadSubtitles { get; }

    /// <summary>
    /// Receives the media streams, including those of external files.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="streams">The streams.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    void SetMediaStreams(BaseItem item, IReadOnlyList<MediaStream> streams, CancellationToken cancellationToken);

    /// <summary>
    /// Receives the attachments.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="attachments">The attachments.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    void SetMediaAttachments(BaseItem item, IReadOnlyList<MediaAttachment> attachments, CancellationToken cancellationToken);

    /// <summary>
    /// Receives the chapters.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="chapters">The chapters.</param>
    /// <param name="directoryService">The directory service.</param>
    /// <param name="extractImages">Whether the library extracts chapter images during a scan.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes once the chapters are processed.</returns>
    Task SetChaptersAsync(BaseItem item, IReadOnlyList<ChapterInfo> chapters, IDirectoryService directoryService, bool extractImages, CancellationToken cancellationToken);

    /// <summary>
    /// Receives the people named in the tags of the file.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="people">The people.</param>
    void SetPeople(BaseItem item, IReadOnlyList<PersonInfo> people);
}
