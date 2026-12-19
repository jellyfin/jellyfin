using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Providers.MediaInfo;

/// <summary>
/// Stores probe results right away, as the legacy scanner does.
/// </summary>
internal sealed class DatabaseProbeResultSink : IProbeResultSink
{
    private readonly ILibraryManager _libraryManager;
    private readonly IChapterManager _chapterManager;
    private readonly IMediaStreamRepository _mediaStreamRepository;
    private readonly IMediaAttachmentRepository _mediaAttachmentRepository;

    /// <summary>
    /// Initializes a new instance of the <see cref="DatabaseProbeResultSink"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="chapterManager">The chapter manager.</param>
    /// <param name="mediaStreamRepository">The media stream repository.</param>
    /// <param name="mediaAttachmentRepository">The attachment repository.</param>
    public DatabaseProbeResultSink(
        ILibraryManager libraryManager,
        IChapterManager chapterManager,
        IMediaStreamRepository mediaStreamRepository,
        IMediaAttachmentRepository mediaAttachmentRepository)
    {
        _libraryManager = libraryManager;
        _chapterManager = chapterManager;
        _mediaStreamRepository = mediaStreamRepository;
        _mediaAttachmentRepository = mediaAttachmentRepository;
    }

    /// <inheritdoc />
    public bool DownloadSubtitles => true;

    /// <inheritdoc />
    public void SetMediaStreams(BaseItem item, IReadOnlyList<MediaStream> streams, CancellationToken cancellationToken)
        => _mediaStreamRepository.SaveMediaStreams(item.Id, streams, cancellationToken);

    /// <inheritdoc />
    public void SetMediaAttachments(BaseItem item, IReadOnlyList<MediaAttachment> attachments, CancellationToken cancellationToken)
        => _mediaAttachmentRepository.SaveMediaAttachments(item.Id, attachments, cancellationToken);

    /// <inheritdoc />
    public async Task SetChaptersAsync(BaseItem item, IReadOnlyList<ChapterInfo> chapters, IDirectoryService directoryService, bool extractImages, CancellationToken cancellationToken)
    {
        if (item is Video video)
        {
            await _chapterManager.RefreshChapterImages(video, directoryService, chapters, extractImages, false, cancellationToken).ConfigureAwait(false);
        }

        _chapterManager.SaveChapters(item, chapters);
    }

    /// <inheritdoc />
    public void SetPeople(BaseItem item, IReadOnlyList<PersonInfo> people)
        => _libraryManager.UpdatePeople(item, people as List<PersonInfo> ?? [.. people]);
}
