namespace Caffeinated.Tests;

/// <summary>
/// A clock that moves only when the test moves it (a <see cref="TimeProvider"/>): code timed by it waits exactly as
/// long as the test says, however loaded the PC running the suite is. <see cref="Advance"/> fires every timer that
/// falls due, in order, on the calling thread; <see cref="WhenWaiting"/> says when something has started waiting.
/// </summary>
public sealed class ManualTime : TimeProvider
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly object _gate = new();
    private readonly List<ManualTimer> _timers = new();
    private TimeSpan _now;
    private TaskCompletionSource _armed = NewSignal();

    /// <summary>How far the test has moved the clock.</summary>
    public TimeSpan Elapsed { get { lock (_gate) return _now; } }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Elapsed.Ticks;
    public override DateTimeOffset GetUtcNow() => Epoch + Elapsed;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    /// <summary>Completes once something is waiting on this clock: at once when a timer is armed already.</summary>
    public Task WhenWaiting()
    {
        lock (_gate)
        {
            if (_timers.Any(t => t.Due is not null)) return Task.CompletedTask;
            if (_armed.Task.IsCompleted) _armed = NewSignal();
            return _armed.Task;
        }
    }

    /// <summary>Moves the clock on, firing every timer due by then in the order they fall due (a timer armed by one of
    /// those callbacks included, when it too falls due in the span).</summary>
    public void Advance(TimeSpan by)
    {
        if (by < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(by), "a clock does not go back");
        TimeSpan until;
        lock (_gate) until = _now + by;
        while (true)
        {
            ManualTimer? next;
            lock (_gate)
            {
                next = _timers.Where(t => t.Due is { } due && due <= until).MinBy(t => t.Due);
                if (next is null)
                {
                    _now = until;
                    return;
                }
                _now = next.Due!.Value;
                next.Due = next.Period > TimeSpan.Zero && next.Period != Timeout.InfiniteTimeSpan ? _now + next.Period : null;
            }
            next.Callback(next.State); // outside the lock: the callback may arm or dispose timers of its own
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        lock (_gate) _timers.Add(timer);
        timer.Change(dueTime, period);
        return timer;
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class ManualTimer(ManualTime clock, TimerCallback callback, object? state) : ITimer
    {
        public TimerCallback Callback { get; } = callback;
        public object? State { get; } = state;
        /// <summary>When it fires next on the clock; null = disarmed.</summary>
        public TimeSpan? Due { get; set; }
        public TimeSpan Period { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._gate)
            {
                if (!clock._timers.Contains(this)) return false; // disposed
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock._now + dueTime;
                Period = period;
                if (Due is not null) clock._armed.TrySetResult();
                return true;
            }
        }

        public void Dispose()
        {
            lock (clock._gate) clock._timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
