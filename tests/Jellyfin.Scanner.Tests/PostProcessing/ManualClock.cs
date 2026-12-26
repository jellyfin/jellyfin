using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Scanner.Tests.PostProcessing;

/// <summary>
/// A clock that only moves when it is told to.
/// </summary>
internal sealed class ManualClock : TimeProvider
{
    private State _state;

    public ManualClock(DateTime now, TimeZoneInfo? timeZone = null)
    {
        LocalTimeZone = timeZone ?? TimeZoneInfo.Utc;
        _state = new State(new DateTimeOffset(now, TimeSpan.Zero), ImmutableDictionary<ManualTimer, DateTimeOffset>.Empty);
    }

    public override TimeZoneInfo LocalTimeZone { get; }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => Volatile.Read(ref _state).Now;

    public override long GetTimestamp() => GetUtcNow().Ticks;

    public void Advance(TimeSpan time)
    {
        ImmutableArray<ManualTimer> due = [];
        ImmutableInterlocked.Update(ref _state, s =>
        {
            var now = s.Now + time;
            due = [.. s.Timers.Where(t => t.Value <= now).OrderBy(t => t.Value).Select(t => t.Key)];
            return new State(now, s.Timers.RemoveRange(due));
        });

        foreach (var timer in due)
        {
            timer.Fire();
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    private void SetTimer(ManualTimer timer, TimeSpan dueTime)
        => ImmutableInterlocked.Update(ref _state, s => s with
        {
            Timers = dueTime >= TimeSpan.Zero ? s.Timers.SetItem(timer, s.Now + dueTime) : s.Timers.Remove(timer)
        });

    private sealed record State(DateTimeOffset Now, ImmutableDictionary<ManualTimer, DateTimeOffset> Timers);

    private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
    {
        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            clock.SetTimer(this, dueTime);
            return true;
        }

        public void Dispose() => clock.SetTimer(this, Timeout.InfiniteTimeSpan);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
