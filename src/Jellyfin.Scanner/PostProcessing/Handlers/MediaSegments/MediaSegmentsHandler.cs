using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using AudioItem = MediaBrowser.Controller.Entities.Audio.Audio;

namespace Jellyfin.Scanner.PostProcessing.Handlers.MediaSegments;

/// <summary>
/// Asks the media segment providers for the intros, credits and so on of an item.
/// </summary>
internal sealed class MediaSegmentsHandler : ItemJobHandler<BaseItem>
{
    private readonly IMediaSegmentManager _mediaSegmentManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediaSegmentsHandler"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="mediaSegmentManager">The media segment manager.</param>
    public MediaSegmentsHandler(ILibraryManager libraryManager, IFileSystem fileSystem, IMediaSegmentManager mediaSegmentManager)
        : base(libraryManager, fileSystem)
    {
        _mediaSegmentManager = mediaSegmentManager;
    }

    /// <inheritdoc />
    public override string JobType => PostProcessingJobTypes.MediaSegments;

    /// <inheritdoc />
    protected override bool IsWanted(BaseItem item, LibraryOptions options)
        => item is Episode or Movie or AudioItem
            && _mediaSegmentManager.GetSupportedProviders(item).Any(p => !options.DisabledMediaSegmentProviders.Contains(p.Name, StringComparer.OrdinalIgnoreCase));

    /// <inheritdoc />
    protected override bool IsAvailable(BaseItem item) => item.IsFileProtocol && FileExists(item.Path);

    /// <inheritdoc />
    protected override async ValueTask<PostProcessingJobOutcome> HandleAsync(BaseItem item, LibraryOptions options, PostProcessingJob job, CancellationToken cancellationToken)
    {
        // The providers get the segments that exist and decide whether there is something to do.
        await _mediaSegmentManager.RunSegmentPluginProviders(item, options, false, cancellationToken).ConfigureAwait(false);
        return PostProcessingJobOutcome.Completed;
    }
}
