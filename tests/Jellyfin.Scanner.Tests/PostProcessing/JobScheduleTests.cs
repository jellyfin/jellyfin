using System;
using System.Collections.Generic;
using System.Globalization;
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

    [Fact]
    public void DailyAtMidnight_IsOpenForATimerThatFiresEarly()
        => Check("23:59:59", "1.04:00", Create(TaskTriggerInfoType.DailyTrigger, 0, 4));

    // In New York, the 1st of November has the time from 01:00 to 02:00 twice, until 06:00 UTC and after it. The 8th of March
    // does not have the time from 02:00 to 03:00, which would begin at 07:00 UTC.
    [Theory]
    [InlineData("00:30", 120, "2026-11-01T04:30Z", "2026-11-01T06:30Z")]
    [InlineData("00:30", 120, "2026-11-01T06:15Z", "2026-11-01T06:30Z")]
    [InlineData("00:30", 120, "2026-11-01T06:45Z", null)]
    [InlineData("01:30", 120, "2026-11-01T05:30Z", "2026-11-01T07:30Z")]
    [InlineData("01:30", 120, "2026-11-01T06:10Z", "2026-11-01T07:30Z")]
    [InlineData("01:30", 30, "2026-11-01T06:30Z", null)]
    [InlineData("01:30", 120, "2026-03-08T06:30Z", "2026-03-08T08:30Z")]
    [InlineData("01:30", 120, "2026-03-08T08:15Z", "2026-03-08T08:30Z")]
    [InlineData("01:30", 120, "2026-03-08T08:30Z", null)]
    [InlineData("02:30", 120, "2026-03-08T07:30Z", "2026-03-08T09:30Z")]
    public void ClocksChange_TimeLimitStaysTheSame(string timeOfDay, int minutes, string now, string? closesAt)
        => CheckInZone("America/New_York", now, closesAt, Create(TaskTriggerInfoType.DailyTrigger, timeOfDay, minutes));

    // The timer of a trigger is set when it has fired, for as long as the clocks differ from its next time. If they are set back
    // before that, it fires an hour too early, and the task must find its window open. Otherwise its jobs would have no limit.
    [Theory]
    [InlineData("America/New_York", "02:00", null, "2026-11-01T06:00Z", "2026-11-01T10:00Z")]
    [InlineData("America/New_York", "02:00", null, "2026-11-01T07:00Z", "2026-11-01T10:00Z")]
    [InlineData("America/New_York", "02:00", null, "2026-11-02T06:00Z", null)]
    [InlineData("America/New_York", "02:00", null, "2026-11-02T07:00Z", "2026-11-02T11:00Z")]
    [InlineData("Europe/Berlin", "02:00", null, "2026-10-25T00:00Z", "2026-10-25T04:00Z")]
    [InlineData("Europe/Berlin", "02:00", null, "2026-10-26T00:00Z", "2026-10-26T04:00Z")]
    [InlineData("America/New_York", "03:00", DayOfWeek.Wednesday, "2026-11-04T07:00Z", "2026-11-04T11:00Z")]
    [InlineData("America/New_York", "03:00", DayOfWeek.Wednesday, "2026-11-11T07:00Z", null)]
    public void ClocksAreSetBack_WindowIsOpenWhenTheTriggerFires(string zone, string timeOfDay, DayOfWeek? day, string now, string? closesAt)
        => CheckInZone(zone, now, closesAt, Create(day is null ? TaskTriggerInfoType.DailyTrigger : TaskTriggerInfoType.WeeklyTrigger, timeOfDay, 240, day));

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

    private static TaskTriggerInfo Create(TaskTriggerInfoType type, string timeOfDay, int minutes, DayOfWeek? day = null)
        => new()
        {
            Type = type,
            TimeOfDayTicks = TimeSpan.Parse(timeOfDay, CultureInfo.InvariantCulture).Ticks,
            MaxRuntimeTicks = TimeSpan.FromMinutes(minutes).Ticks,
            DayOfWeek = day
        };

    private static void CheckInZone(string zone, string now, string? closesAt, TaskTriggerInfo trigger)
    {
        var clock = new ManualClock(DateTimeOffset.Parse(now, CultureInfo.InvariantCulture).UtcDateTime, TimeZoneInfo.FindSystemTimeZoneById(zone));
        var expected = closesAt is null ? JobTiming.Closed : new JobTiming(true, true, DateTimeOffset.Parse(closesAt, CultureInfo.InvariantCulture));
        Assert.Equal(expected, GetTiming(clock, [trigger]));
    }

    private static void Check(string now, string? closesAt, params TaskTriggerInfo[] triggers)
    {
        var expected = closesAt is null
            ? JobTiming.Closed
            : new JobTiming(true, true, new DateTimeOffset(2026, 6, 10, 0, 0, 0, TimeSpan.Zero) + TimeSpan.Parse(closesAt, CultureInfo.InvariantCulture));
        Assert.Equal(expected, GetTiming(now, triggers));
    }

    private static JobTiming GetTiming(string now, TaskTriggerInfo[] triggers)
        => GetTiming(new ManualClock(new DateTime(2026, 6, 10, 0, 0, 0, DateTimeKind.Utc) + TimeSpan.Parse(now, CultureInfo.InvariantCulture)), triggers);

    private static JobTiming GetTiming(ManualClock clock, TaskTriggerInfo[] triggers)
    {
        var worker = new Mock<IScheduledTaskWorker>();
        worker.Setup(w => w.ScheduledTask).Returns(Mock.Of<IScheduledTask>(t => t.Key == "RefreshChapterImages"));
        worker.Setup(w => w.Triggers).Returns(triggers);
        var schedule = new JobSchedule(Mock.Of<ITaskManager>(t => t.ScheduledTasks == new[] { worker.Object }), clock);
        return schedule.GetTiming(PostProcessingJobTypes.ChapterImages);
    }
}
