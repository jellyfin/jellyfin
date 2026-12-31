using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.MediaEncoding.Hls.Extractors;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.PostProcessing.Handlers.Keyframes;

/// <summary>
/// Finds the keyframes of a video.
/// </summary>
internal sealed class KeyframesHandler : ItemJobHandler<Video>
{
    private readonly IKeyframeManager _keyframeManager;
    private readonly IKeyframeExtractor[] _extractors;

    /// <summary>
    /// Initializes a new instance of the <see cref="KeyframesHandler"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="keyframeManager">The keyframe manager.</param>
    /// <param name="extractors">The extractors. They store what they find.</param>
    public KeyframesHandler(
        ILibraryManager libraryManager,
        IFileSystem fileSystem,
        IKeyframeManager keyframeManager,
        IEnumerable<IKeyframeExtractor> extractors)
        : base(libraryManager, fileSystem)
    {
        _keyframeManager = keyframeManager;

        // Reading them from the container is much faster than going through the whole file.
        _extractors = extractors.OrderByDescending(e => e.IsMetadataBased).ToArray();
    }

    /// <inheritdoc />
    public override string JobType => PostProcessingJobTypes.Keyframes;

    /// <inheritdoc />
    protected override bool IsWanted(Video item, LibraryOptions options) => item is { VideoType: VideoType.VideoFile, IsPlaceHolder: false };

    /// <inheritdoc />
    protected override ValueTask<PostProcessingJobOutcome> HandleAsync(Video item, LibraryOptions options, PostProcessingJob job, CancellationToken cancellationToken)
    {
        if (_keyframeManager.GetKeyframeData(item.Id).Count > 0)
        {
            return ValueTask.FromResult(PostProcessingJobOutcome.Skipped);
        }

        foreach (var extractor in _extractors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (extractor.TryExtractKeyframes(item.Id, item.Path, out _))
            {
                return ValueTask.FromResult(PostProcessingJobOutcome.Completed);
            }
        }

        return ValueTask.FromResult(PostProcessingJobOutcome.Failed);
    }
}
