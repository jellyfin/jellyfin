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

namespace MediaBrowser.Providers.Trickplay;

/// <summary>
/// Queues the generation of trickplay images for all videos.
/// </summary>
public class TrickplayImagesTask : IScheduledTask
{
    private readonly ILibraryManager _libraryManager;
    private readonly IPostProcessingQueue _queue;
    private readonly ILocalizationManager _localization;

    /// <summary>
    /// Initializes a new instance of the <see cref="TrickplayImagesTask"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="queue">The post-processing queue.</param>
    /// <param name="localization">The localization manager.</param>
    public TrickplayImagesTask(ILibraryManager libraryManager, IPostProcessingQueue queue, ILocalizationManager localization)
    {
        _libraryManager = libraryManager;
        _queue = queue;
        _localization = localization;
    }

    /// <inheritdoc />
    public string Name => _localization.GetLocalizedString("TaskRefreshTrickplayImages");

    /// <inheritdoc />
    public string Description => _localization.GetLocalizedString("TaskRefreshTrickplayImagesDescription");

    /// <inheritdoc />
    public string Key => "RefreshTrickPlayImages";

    /// <inheritdoc />
    public string Category => _localization.GetLocalizedString("TasksLibraryCategory");

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return
        [
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.DailyTrigger,
                TimeOfDayTicks = TimeSpan.FromHours(3).Ticks
            }
        ];
    }

    /// <inheritdoc />
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var videoIds = _libraryManager.GetItemIds(new InternalItemsQuery
        {
            MediaTypes = [MediaType.Video],
            SourceTypes = [SourceType.Library],
            IsVirtualItem = false,
            IsFolder = false,
            Recursive = true,
            IncludeOwnedItems = true
        });

        return _queue.BackfillAsync(PostProcessingJobTypes.Trickplay, videoIds, progress, -20, cancellationToken);
    }
}
