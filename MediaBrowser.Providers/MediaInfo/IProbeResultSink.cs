using System.Collections.Generic;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Providers.MediaInfo;

/// <summary>
/// Receives what probing a media file finds, apart from the values that are set on the item itself.
/// </summary>
public interface IProbeResultSink
{
    /// <summary>
    /// Receives the media streams, including those of external files.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="streams">The streams.</param>
    void SetMediaStreams(BaseItem item, IReadOnlyList<MediaStream> streams);

    /// <summary>
    /// Receives the attachments.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="attachments">The attachments.</param>
    void SetMediaAttachments(BaseItem item, IReadOnlyList<MediaAttachment> attachments);

    /// <summary>
    /// Receives the chapters.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="chapters">The chapters.</param>
    void SetChapters(BaseItem item, IReadOnlyList<ChapterInfo> chapters);

    /// <summary>
    /// Receives the people named in the tags of the file.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="people">The people.</param>
    void SetPeople(BaseItem item, IReadOnlyList<PersonInfo> people);
}
