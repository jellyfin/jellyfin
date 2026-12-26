using System;
using System.Collections.Generic;
using System.Linq;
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
/// Queues the loudness measurement for the songs and albums that miss it.
/// </summary>
public class AudioNormalizationTask : IScheduledTask
{
    private readonly ILibraryManager _libraryManager;
    private readonly IPostProcessingQueue _queue;
    private readonly ILocalizationManager _localization;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioNormalizationTask"/> class.
    /// </summary>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="queue">Instance of the <see cref="IPostProcessingQueue"/> interface.</param>
    /// <param name="localizationManager">Instance of the <see cref="ILocalizationManager"/> interface.</param>
    public AudioNormalizationTask(ILibraryManager libraryManager, IPostProcessingQueue queue, ILocalizationManager localizationManager)
    {
        _libraryManager = libraryManager;
        _queue = queue;
        _localization = localizationManager;
    }

    /// <inheritdoc />
    public string Name => _localization.GetLocalizedString("TaskAudioNormalization");

    /// <inheritdoc />
    public string Description => _localization.GetLocalizedString("TaskAudioNormalizationDescription");

    /// <inheritdoc />
    public string Category => _localization.GetLocalizedString("TasksLibraryCategory");

    /// <inheritdoc />
    public string Key => "AudioNormalization";

    /// <inheritdoc />
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var itemIds = new List<Guid>();
        foreach (var library in _libraryManager.RootFolder.Children.Where(l => _libraryManager.GetLibraryOptions(l).EnableLUFSScan))
        {
            cancellationToken.ThrowIfCancellationRequested();

            itemIds.AddRange(_libraryManager
                .GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.MusicAlbum, BaseItemKind.Audio], Parent = library, Recursive = true })
                .Where(i => !i.NormalizationGain.HasValue && !i.LUFS.HasValue)
                .Select(i => i.Id));
        }

        return _queue.BackfillAsync(PostProcessingJobTypes.AudioNormalization, itemIds, progress, -10, cancellationToken);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.IntervalTrigger,
            IntervalTicks = TimeSpan.FromHours(24).Ticks
        };
    }
}
