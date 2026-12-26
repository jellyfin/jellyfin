using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using AudioItem = MediaBrowser.Controller.Entities.Audio.Audio;

namespace Jellyfin.Scanner.PostProcessing.Handlers.Audio;

/// <summary>
/// Measures how loud a song or an album is, so that clients can play everything at the same volume.
/// </summary>
/// <remarks>
/// Like the other jobs of Stage 5, it stores its result itself. Stage 4 would tell everybody that the item was updated, and write
/// its metadata file, which does not have the value.
/// </remarks>
internal sealed class AudioNormalizationHandler : ItemJobHandler<BaseItem>
{
    private readonly ILoudnessMeter _meter;
    private readonly IItemPersistenceService _persistenceService;
    private readonly IPostProcessingQueue _queue;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioNormalizationHandler"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="meter">Measures the files.</param>
    /// <param name="persistenceService">Saves the items.</param>
    /// <param name="queue">The queue, for the albums.</param>
    public AudioNormalizationHandler(
        ILibraryManager libraryManager,
        IFileSystem fileSystem,
        ILoudnessMeter meter,
        IItemPersistenceService persistenceService,
        IPostProcessingQueue queue)
        : base(libraryManager, fileSystem)
    {
        _meter = meter;
        _persistenceService = persistenceService;
        _queue = queue;
    }

    /// <inheritdoc />
    public override string JobType => PostProcessingJobTypes.AudioNormalization;

    /// <inheritdoc />
    protected override bool IsWanted(BaseItem item, LibraryOptions options) => options.EnableLUFSScan;

    /// <inheritdoc />
    protected override async ValueTask<PostProcessingJobOutcome> HandleAsync(BaseItem item, LibraryOptions options, PostProcessingJob job, CancellationToken cancellationToken)
    {
        // Jobs of scans are for files that are new or were modified, so what was measured before is out of date.
        var isModified = job.CorrelationId is not null;
        var paths = GetPaths(item);
        var outcome = PostProcessingJobOutcome.Skipped;
        if (paths.Count > 0 && !item.NormalizationGain.HasValue && (isModified || !item.LUFS.HasValue))
        {
            outcome = await MeasureAsync(item, paths, cancellationToken).ConfigureAwait(false);
        }

        if (isModified && outcome != PostProcessingJobOutcome.Retry && (item as AudioItem)?.AlbumEntity is { } album)
        {
            // Comes after the other songs of the scan, as the album should be measured once.
            await _queue.EnqueueAsync(
                [new PostProcessingJob { ItemId = album.Id, JobType = JobType, Priority = job.Priority - 1, IgnoresSchedule = job.IgnoresSchedule, CorrelationId = job.CorrelationId }],
                cancellationToken).ConfigureAwait(false);
        }

        return outcome;
    }

    private List<string> GetPaths(BaseItem item)
    {
        switch (item)
        {
            case AudioBook:
                return [];
            case AudioItem:
                return [item.Path];
            case MusicAlbum album:
                // The album is as loud as its song if there is only one.
                var paths = album.Tracks.Where(t => t.IsFileProtocol && FileExists(t.Path)).Select(t => t.Path).ToList();
                return paths.Count > 1 ? paths : [];
            default:
                return [];
        }
    }

    private async Task<PostProcessingJobOutcome> MeasureAsync(BaseItem item, List<string> paths, CancellationToken cancellationToken)
    {
        var loudness = await _meter.MeasureAsync(paths, cancellationToken).ConfigureAwait(false);
        if (loudness is null)
        {
            return PostProcessingJobOutcome.Retry;
        }

        // Measuring takes a while. The item may have been edited or deleted since.
        if (LibraryManager.GetItemById(item.Id) is not { } current)
        {
            return PostProcessingJobOutcome.Skipped;
        }

        current.LUFS = loudness;
        _persistenceService.SaveItems([current], cancellationToken);
        return PostProcessingJobOutcome.Completed;
    }
}
