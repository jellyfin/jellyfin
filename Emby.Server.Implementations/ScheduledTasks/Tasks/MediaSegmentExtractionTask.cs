using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.Tasks;

namespace Emby.Server.Implementations.ScheduledTasks.Tasks;

/// <summary>
/// Queues the search for media segments in all videos and songs.
/// </summary>
public class MediaSegmentExtractionTask : IScheduledTask
{
    private static readonly BaseItemKind[] _itemTypes = [BaseItemKind.Episode, BaseItemKind.Movie, BaseItemKind.Audio, BaseItemKind.AudioBook];

    private readonly ILibraryManager _libraryManager;
    private readonly IPostProcessingQueue _queue;
    private readonly ILocalizationManager _localization;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediaSegmentExtractionTask" /> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="queue">The post-processing queue.</param>
    /// <param name="localization">The localization manager.</param>
    public MediaSegmentExtractionTask(ILibraryManager libraryManager, IPostProcessingQueue queue, ILocalizationManager localization)
    {
        _libraryManager = libraryManager;
        _queue = queue;
        _localization = localization;
    }

    /// <inheritdoc/>
    public string Name => _localization.GetLocalizedString("TaskExtractMediaSegments");

    /// <inheritdoc/>
    public string Description => _localization.GetLocalizedString("TaskExtractMediaSegmentsDescription");

    /// <inheritdoc/>
    public string Category => _localization.GetLocalizedString("TasksLibraryCategory");

    /// <inheritdoc/>
    public string Key => "TaskExtractMediaSegments";

    /// <inheritdoc/>
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var itemIds = _libraryManager.GetItemIds(new InternalItemsQuery
        {
            MediaTypes = [MediaType.Video, MediaType.Audio],
            IsVirtualItem = false,
            IncludeItemTypes = _itemTypes,
            SourceTypes = [SourceType.Library],
            Recursive = true,
            IncludeOwnedItems = true
        });

        return _queue.BackfillAsync(PostProcessingJobTypes.MediaSegments, itemIds, progress, 0, cancellationToken);
    }

    /// <inheritdoc/>
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.IntervalTrigger,
            IntervalTicks = TimeSpan.FromHours(12).Ticks
        };
    }
}
