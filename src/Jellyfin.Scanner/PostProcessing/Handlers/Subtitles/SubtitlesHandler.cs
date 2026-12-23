using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.PostProcessing.Handlers.Subtitles;

/// <summary>
/// Extracts the subtitles in a video, so that playing it does not have to wait for that, and downloads those that are missing.
/// </summary>
internal sealed class SubtitlesHandler : ItemJobHandler<Video>
{
    private readonly IFileSystem _fileSystem;
    private readonly ISubtitleEncoder _subtitleEncoder;
    private readonly ISubtitleManager _subtitleManager;
    private readonly IProviderManager _providerManager;
    private readonly ILocalizationManager _localization;
    private readonly IServerConfigurationManager _configurationManager;
    private readonly ILogger<SubtitlesHandler> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtitlesHandler"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="subtitleEncoder">Extracts subtitles.</param>
    /// <param name="subtitleManager">Downloads subtitles.</param>
    /// <param name="providerManager">The provider manager.</param>
    /// <param name="localization">The localization manager.</param>
    /// <param name="configurationManager">The configuration manager.</param>
    /// <param name="logger">The logger.</param>
    public SubtitlesHandler(
        ILibraryManager libraryManager,
        IFileSystem fileSystem,
        ISubtitleEncoder subtitleEncoder,
        ISubtitleManager subtitleManager,
        IProviderManager providerManager,
        ILocalizationManager localization,
        IServerConfigurationManager configurationManager,
        ILogger<SubtitlesHandler> logger)
        : base(libraryManager, fileSystem)
    {
        _fileSystem = fileSystem;
        _subtitleEncoder = subtitleEncoder;
        _subtitleManager = subtitleManager;
        _providerManager = providerManager;
        _localization = localization;
        _configurationManager = configurationManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public override string JobType => PostProcessingJobTypes.Subtitles;

    /// <inheritdoc />
    protected override bool IsWanted(Video item, LibraryOptions options)
        => item is { VideoType: VideoType.VideoFile, IsPlaceHolder: false }
            && (_configurationManager.GetEncodingOptions().EnableSubtitleExtraction || options.SubtitleDownloadLanguages is { Length: > 0 });

    /// <inheritdoc />
    protected override async ValueTask<PostProcessingJobOutcome> HandleAsync(Video item, LibraryOptions options, PostProcessingJob job, CancellationToken cancellationToken)
    {
        var hasExtracted = await ExtractAsync(item, cancellationToken).ConfigureAwait(false);
        var hasDownloaded = await DownloadAsync(item, options, cancellationToken).ConfigureAwait(false);
        return hasExtracted || hasDownloaded ? PostProcessingJobOutcome.Completed : PostProcessingJobOutcome.Skipped;
    }

    private async Task<bool> ExtractAsync(Video item, CancellationToken cancellationToken)
    {
        if (!_configurationManager.GetEncodingOptions().EnableSubtitleExtraction
            || !item.GetMediaStreams().Any(s => s is { IsExternal: false, IsExtractableSubtitleStream: true }))
        {
            return false;
        }

        // The other versions have their own jobs.
        var id = item.Id.ToString("N", CultureInfo.InvariantCulture);
        var source = item.GetMediaSources(false).FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
        if (source is null)
        {
            return false;
        }

        // It leaves out what is in the cache already, and reports neither errors nor that it was cancelled.
        await _subtitleEncoder.ExtractAllExtractableSubtitles(source, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return true;
    }

    private async Task<bool> DownloadAsync(Video item, LibraryOptions options, CancellationToken cancellationToken)
    {
        if (options.SubtitleDownloadLanguages is not { Length: > 0 } languages)
        {
            return false;
        }

        // It leaves out the languages that are there already. What is not found or is over the limit of a provider is left
        // to the next run of the scheduled task, as trying again soon only uses up the limit.
        var downloaded = await new SubtitleDownloader(_logger, _subtitleManager, _localization).DownloadSubtitles(
            item,
            item.GetMediaStreams(),
            options.SkipSubtitlesIfEmbeddedSubtitlesPresent,
            options.SkipSubtitlesIfAudioTrackMatches,
            options.RequirePerfectSubtitleMatch,
            languages,
            options.DisabledSubtitleFetchers,
            options.SubtitleFetcherOrder,
            true,
            cancellationToken).ConfigureAwait(false);
        if (downloaded.Count == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }

        // Adds the new files to the streams of the video.
        await _providerManager.RefreshSingleItem(item, new MetadataRefreshOptions(new DirectoryService(_fileSystem)), cancellationToken).ConfigureAwait(false);
        return true;
    }
}
