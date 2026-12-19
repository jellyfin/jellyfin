using System;
using Emby.Server.Implementations.ScheduledTasks.Triggers;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.ScheduledTasks;

public class IntervalTriggerTests
{
    private static readonly DateTime _now = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void GetNextTriggerDate_OverdueTask_RunsShortlyAfterStartup()
    {
        // Last finished two days ago with a daily interval: the task is
        // overdue, so it should run a minute after startup rather than a
        // full interval after every restart.
        var result = IntervalTrigger.GetNextTriggerDate(
            _now,
            _now.AddDays(-2),
            DateTime.MinValue,
            TimeSpan.FromHours(24));

        Assert.Equal(_now.AddMinutes(1), result);
    }

    [Fact]
    public void GetNextTriggerDate_RecentRun_WaitsFullIntervalFromEnd()
    {
        var lastEnd = _now.AddHours(-1);

        var result = IntervalTrigger.GetNextTriggerDate(
            _now,
            lastEnd,
            DateTime.MinValue,
            TimeSpan.FromHours(24));

        Assert.Equal(lastEnd.AddHours(24), result);
    }

    [Fact]
    public void GetNextTriggerDate_LastStartAfterLastEnd_UsesLastStart()
    {
        var lastStart = _now.AddMinutes(-30);

        var result = IntervalTrigger.GetNextTriggerDate(
            _now,
            _now.AddHours(-2),
            lastStart,
            TimeSpan.FromHours(6));

        Assert.Equal(lastStart.AddHours(6), result);
    }

    [Fact]
    public void GetNextTriggerDate_DueWithinAMinute_UsesOneMinuteFloor()
    {
        // Due in 30 seconds, but the one-minute floor still applies.
        var result = IntervalTrigger.GetNextTriggerDate(
            _now,
            _now.AddHours(-24).AddSeconds(30),
            DateTime.MinValue,
            TimeSpan.FromHours(24));

        Assert.Equal(_now.AddMinutes(1), result);
    }
}
