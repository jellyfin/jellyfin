using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.PostProcessing.Handlers.ChapterImages;

/// <summary>
/// Extracts the images of the chapters of a video, or removes them if they are turned off.
/// </summary>
internal sealed class ChapterImagesHandler : ItemJobHandler<Video>
{
    private readonly IChapterManager _chapterManager;
    private readonly IFileSystem _fileSystem;

    /// <summary>
    /// Initializes a new instance of the <see cref="ChapterImagesHandler"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="chapterManager">The chapter manager.</param>
    public ChapterImagesHandler(ILibraryManager libraryManager, IFileSystem fileSystem, IChapterManager chapterManager)
        : base(libraryManager, fileSystem)
    {
        _chapterManager = chapterManager;
        _fileSystem = fileSystem;
    }

    /// <inheritdoc />
    public override string JobType => PostProcessingJobTypes.ChapterImages;

    /// <inheritdoc />
    protected override async ValueTask<PostProcessingJobOutcome> HandleAsync(Video item, LibraryOptions options, PostProcessingJob job, CancellationToken cancellationToken)
    {
        var chapters = _chapterManager.GetChapters(item.Id);
        var isDone = options.EnableChapterImageExtraction
            ? chapters.All(c => !string.IsNullOrEmpty(c.ImagePath) && FileExists(c.ImagePath))
            : chapters.All(c => string.IsNullOrEmpty(c.ImagePath));
        if (isDone)
        {
            return PostProcessingJobOutcome.Skipped;
        }

        // It only extracts the images that are missing.
        var success = await _chapterManager.RefreshChapterImages(
            item,
            new DirectoryService(_fileSystem),
            chapters,
            options.EnableChapterImageExtraction,
            true,
            cancellationToken).ConfigureAwait(false);
        return success ? PostProcessingJobOutcome.Completed : PostProcessingJobOutcome.Retry;
    }
}
