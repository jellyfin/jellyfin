using System;
using System.Collections.Generic;
using System.Linq;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using Jellyfin.MediaEncoding.Hls.ScheduledTasks;
using Jellyfin.Scanner.PostProcessing.Queue;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.Tasks;
using MediaBrowser.Providers.Lyric;
using MediaBrowser.Providers.MediaInfo;
using MediaBrowser.Providers.Trickplay;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.PostProcessing;

/// <summary>
/// How the triggers of the scheduled tasks decide when jobs run. The 10th of June 2026 is a Wednesday.
/// </summary>
public class JobScheduleTests
{
    [Theory]
    [InlineData("01:58", null)]
    [InlineData("02:00", "06:00")]
    [InlineData("05:59", "06:00")]
    [InlineData("06:00", null)]
    [InlineData("12:00", null)]
    public void Daily_IsOpenUntilTheTimeLimit(string now, string? closesAt)
        => Check(now, closesAt, Create(TaskTriggerInfoType.DailyTrigger, 2, 4));

    [Theory]
    [InlineData("22:00", null)]
    [InlineData("23:30", "1.02:00")]
    [InlineData("01:30", "02:00")]
    [InlineData("02:00", null)]
    public void DailyOverMidnight_IsOpenOnTheNextDay(string now, string? closesAt)
        => Check(now, closesAt, Create(TaskTriggerInfoType.DailyTrigger, 23, 3));

    [Theory]
    [InlineData(DayOfWeek.Wednesday, 20, "12:00", null)]
    [InlineData(DayOfWeek.Wednesday, 11, "12:00", "15:00")]
    [InlineData(DayOfWeek.Tuesday, 23, "02:00", "03:00")]
    [InlineData(DayOfWeek.Tuesday, 11, "12:00", null)]
    public void Weekly_IsOpenOnItsDay(DayOfWeek day, int hour, string now, string? closesAt)
        => Check(now, closesAt, Create(TaskTriggerInfoType.WeeklyTrigger, hour, 4, day));

    [Fact]
    public void SeveralTriggers_TheLastEndCounts()
        => Check("12:00", "16:00", Create(TaskTriggerInfoType.DailyTrigger, 11, 2), Create(TaskTriggerInfoType.DailyTrigger, 8, 8), Create(TaskTriggerInfoType.DailyTrigger, 1, 1));

    [Fact]
    public void WithoutTimeLimitOrAtStartup_JobsWaitForTheTask()
    {
        Check("12:00", null, Create(TaskTriggerInfoType.DailyTrigger, 11, null));
        Check("12:00", null, new TaskTriggerInfo { Type = TaskTriggerInfoType.StartupTrigger });
    }

    [Fact]
    public void Interval_IsAlwaysOpen()
        => Assert.Equal(
            JobTiming.Anytime,
            GetTiming("12:00", [Create(TaskTriggerInfoType.DailyTrigger, 2, 4), new TaskTriggerInfo { Type = TaskTriggerInfoType.IntervalTrigger, IntervalTicks = 1 }]));

    [Fact]
    public void NoTrigger_RunsOnRequest() => Assert.Equal(JobTiming.OnRequest, GetTiming("12:00", []));

    [Fact]
    public void NoTask_IsAlwaysOpen()
    {
        var schedule = new JobSchedule(Mock.Of<ITaskManager>(t => t.ScheduledTasks == Array.Empty<IScheduledTaskWorker>()), new ManualClock(DateTime.UnixEpoch));

        Assert.Equal(JobTiming.Anytime, schedule.GetTiming(PostProcessingJobTypes.Trickplay));
        Assert.Equal(JobTiming.Anytime, schedule.GetTiming("OfPlugin"));
    }

    [Fact]
    public void TaskKeys_AreThoseOfTheTasks()
    {
        var libraryManager = Mock.Of<ILibraryManager>();
        var queue = Mock.Of<IPostProcessingQueue>();
        var localization = Mock.Of<ILocalizationManager>();
        Dictionary<string, IScheduledTask> tasks = new()
        {
            [PostProcessingJobTypes.ChapterImages] = new ChapterImagesTask(libraryManager, queue, localization),
            [PostProcessingJobTypes.Trickplay] = new TrickplayImagesTask(libraryManager, queue, localization),
            [PostProcessingJobTypes.MediaSegments] = new MediaSegmentExtractionTask(libraryManager, queue, localization),
            [PostProcessingJobTypes.Subtitles] = new SubtitleScheduledTask(libraryManager, queue, localization, []),
            [PostProcessingJobTypes.Keyframes] = new KeyframeExtractionScheduledTask(localization, libraryManager, queue),
            [PostProcessingJobTypes.Lyrics] = new LyricScheduledTask(libraryManager, queue, localization),
            [PostProcessingJobTypes.AudioNormalization] = new AudioNormalizationTask(libraryManager, queue, localization)
        };

        Assert.Equal(tasks.ToDictionary(t => t.Key, t => t.Value.Key), JobSchedule.TaskKeys);
    }

    private static TaskTriggerInfo Create(TaskTriggerInfoType type, int hour, int? limit, DayOfWeek? day = null)
        => new()
        {
            Type = type,
            TimeOfDayTicks = TimeSpan.FromHours(hour).Ticks,
            MaxRuntimeTicks = limit is null ? null : TimeSpan.FromHours(limit.Value).Ticks,
            DayOfWeek = day
        };

    private static void Check(string now, string? closesAt, params TaskTriggerInfo[] triggers)
    {
        var expected = closesAt is null
            ? JobTiming.Closed
            : new JobTiming(true, true, new DateTimeOffset(2026, 6, 10, 0, 0, 0, TimeSpan.Zero) + TimeSpan.Parse(closesAt, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(expected, GetTiming(now, triggers));
    }

    private static JobTiming GetTiming(string now, TaskTriggerInfo[] triggers)
    {
        var clock = new ManualClock(new DateTime(2026, 6, 10, 0, 0, 0, DateTimeKind.Utc) + TimeSpan.Parse(now, System.Globalization.CultureInfo.InvariantCulture));
        var worker = new Mock<IScheduledTaskWorker>();
        worker.Setup(w => w.ScheduledTask).Returns(Mock.Of<IScheduledTask>(t => t.Key == "RefreshChapterImages"));
        worker.Setup(w => w.Triggers).Returns(triggers);
        var schedule = new JobSchedule(Mock.Of<ITaskManager>(t => t.ScheduledTasks == new[] { worker.Object }), clock);
        return schedule.GetTiming(PostProcessingJobTypes.ChapterImages);
    }
}
