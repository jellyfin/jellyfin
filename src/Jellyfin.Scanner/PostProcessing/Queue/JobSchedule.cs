using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Scanner.PostProcessing.Queue;

/// <summary>
/// Derives when jobs may run from the triggers of the scheduled tasks, so that what an admin has set for a task also
/// applies to the jobs of its type.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>An interval does not name a time of the day: the jobs run at any time.</description></item>
/// <item><description>A time of the day with a time limit: the jobs run from then until the limit.</description></item>
/// <item><description>A time of the day without a time limit, or the start of the server: the jobs wait for the task, which
/// releases them.</description></item>
/// <item><description>No trigger: the jobs only run when somebody starts the task.</description></item>
/// <item><description>No task, as with the job types of most plugins: the jobs run at any time.</description></item>
/// </list>
/// </remarks>
internal sealed class JobSchedule
{
    // Timers can fire a little before their time. The task must find its own window open.
    private static readonly TimeSpan _tolerance = TimeSpan.FromMinutes(1);

    private static readonly Dictionary<string, string> _taskKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        [PostProcessingJobTypes.ChapterImages] = "RefreshChapterImages",
        [PostProcessingJobTypes.Trickplay] = "RefreshTrickPlayImages",
        [PostProcessingJobTypes.MediaSegments] = "TaskExtractMediaSegments",
        [PostProcessingJobTypes.Subtitles] = "DownloadSubtitles",
        [PostProcessingJobTypes.Keyframes] = "KeyframeExtraction",
        [PostProcessingJobTypes.Lyrics] = "DownloadLyrics",
        [PostProcessingJobTypes.AudioNormalization] = "AudioNormalization"
    };

    private readonly ITaskManager _taskManager;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="JobSchedule"/> class.
    /// </summary>
    /// <param name="taskManager">The task manager.</param>
    /// <param name="timeProvider">The clock.</param>
    public JobSchedule(ITaskManager taskManager, TimeProvider timeProvider)
    {
        _taskManager = taskManager;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Gets the keys of the scheduled tasks by job type.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> TaskKeys => _taskKeys;

    /// <summary>
    /// Checks whether the jobs of a type may run now.
    /// </summary>
    /// <param name="jobType">The job type.</param>
    /// <returns>The timing.</returns>
    public JobTiming GetTiming(string jobType)
    {
        if (!_taskKeys.TryGetValue(jobType, out var key)
            || _taskManager.ScheduledTasks.FirstOrDefault(t => string.Equals(t.ScheduledTask.Key, key, StringComparison.Ordinal)) is not { } task)
        {
            return JobTiming.Anytime;
        }

        var triggers = task.Triggers;
        if (triggers.Count == 0)
        {
            return JobTiming.OnRequest;
        }

        if (triggers.Any(t => t.Type == TaskTriggerInfoType.IntervalTrigger))
        {
            return JobTiming.Anytime;
        }

        var now = _timeProvider.GetLocalNow();
        var closesAt = triggers.Max(t => GetEnd(t, now));
        return closesAt is null ? JobTiming.Closed : new JobTiming(true, true, closesAt);
    }

    private DateTimeOffset? GetEnd(TaskTriggerInfo trigger, DateTimeOffset now)
    {
        if (trigger.TimeOfDayTicks is not { } timeOfDay
            || trigger.MaxRuntimeTicks is not > 0
            || trigger.Type is not (TaskTriggerInfoType.DailyTrigger or TaskTriggerInfoType.WeeklyTrigger))
        {
            return null;
        }

        // The latest start, which can be yesterday or longer ago. Just before midnight, it can be that of tomorrow.
        var isWeekly = trigger.Type == TaskTriggerInfoType.WeeklyTrigger;
        var time = now.Date.AddDays(1).AddTicks(timeOfDay);
        while ((isWeekly && time.DayOfWeek != trigger.DayOfWeek) || GetStart(time, isWeekly ? 7 : 1) - _tolerance > now)
        {
            time = time.AddDays(-1);
        }

        var end = GetStart(time, isWeekly ? 7 : 1).AddTicks(trigger.MaxRuntimeTicks.Value);
        return end > now ? end : null;
    }

    // Triggers are set in local time. When one has fired, its timer is set for as long as the clocks differ from the next time.
    // If they are set back before that, it fires that much too early, and the task must find its own window open.
    private DateTimeOffset GetStart(DateTime time, int daysBetween)
    {
        var offset = GetOffset(time);
        var offsetOfTimer = GetOffset(time.AddDays(-daysBetween));
        return new DateTimeOffset(time, offsetOfTimer > offset ? offsetOfTimer : offset);
    }

    // A time that the clocks show twice is the first of the two.
    private TimeSpan GetOffset(DateTime time)
        => _timeProvider.LocalTimeZone.IsAmbiguousTime(time)
            ? _timeProvider.LocalTimeZone.GetAmbiguousTimeOffsets(time).Max()
            : _timeProvider.LocalTimeZone.GetUtcOffset(time);
}
