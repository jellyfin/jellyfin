using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Controller.Trickplay;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.PostProcessing.Handlers.Trickplay;

/// <summary>
/// Generates the trickplay images of a video. Also finds those that somebody put next to the media, and removes generated
/// ones if trickplay is turned off.
/// </summary>
internal sealed class TrickplayHandler : ItemJobHandler<Video>
{
    private readonly ITrickplayManager _trickplayManager;
    private readonly IServerConfigurationManager _configurationManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="TrickplayHandler"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="trickplayManager">The trickplay manager.</param>
    /// <param name="configurationManager">The configuration manager.</param>
    public TrickplayHandler(
        ILibraryManager libraryManager,
        IFileSystem fileSystem,
        ITrickplayManager trickplayManager,
        IServerConfigurationManager configurationManager)
        : base(libraryManager, fileSystem)
    {
        _trickplayManager = trickplayManager;
        _configurationManager = configurationManager;
    }

    /// <inheritdoc />
    public override string JobType => PostProcessingJobTypes.Trickplay;

    /// <inheritdoc />
    protected override bool IsWanted(Video item, LibraryOptions options)
    {
        // What the trickplay manager leaves out without saying so. If the library should have no images, it removes those from before.
        return item is { VideoType: VideoType.VideoFile, IsPlaceHolder: false, IsCompleteMedia: true }
            && item.RunTimeTicks >= TimeSpan.FromMilliseconds(_configurationManager.Configuration.TrickplayOptions.Interval).Ticks
            && !string.Equals(Path.GetFileName(Path.GetDirectoryName(item.Path)), "backdrops", StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    protected override async ValueTask<PostProcessingJobOutcome> HandleAsync(Video item, LibraryOptions options, PostProcessingJob job, CancellationToken cancellationToken)
    {
        if (!item.GetMediaStreams().Any(s => s.Type == MediaStreamType.Video))
        {
            return PostProcessingJobOutcome.Skipped;
        }

        // Otherwise it only generates the resolutions that are missing. It logs errors instead of reporting them. When it replaces
        // the images, it does not check whether the library should have any.
        var replace = job.ReplaceExisting && options.EnableTrickplayImageExtraction;
        await _trickplayManager.RefreshTrickplayDataAsync(item, replace, options, cancellationToken).ConfigureAwait(false);
        if (!options.EnableTrickplayImageExtraction)
        {
            return PostProcessingJobOutcome.Completed;
        }

        var resolutions = await _trickplayManager.GetTrickplayResolutions(item.Id).ConfigureAwait(false);
        return resolutions.Count > 0 ? PostProcessingJobOutcome.Completed : PostProcessingJobOutcome.Retry;
    }
}
