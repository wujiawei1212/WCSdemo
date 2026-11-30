namespace WcsDemo.Wcs.Tests;

/// <summary>确定性时间提供者：用于即时推进超时、心跳与改道计时。</summary>
public sealed class TestTimeProvider : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<TestTimer> _timers = [];
    private DateTimeOffset _utcNow;

    public TestTimeProvider(DateTimeOffset? initialUtcNow = null)
    {
        _utcNow = initialUtcNow ?? new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
            return _utcNow;
    }

    public void Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(delta), "时间推进量不能为负");

        List<(TestTimer Timer, TimerCallback Callback, object? State)> due = [];
        lock (_gate)
        {
            _utcNow += delta;
            foreach (var timer in _timers.ToArray())
            {
                if (timer.IsDue(_utcNow))
                {
                    due.Add((timer, timer.Callback, timer.State));
                    timer.AdvanceNext(_utcNow);
                }
            }
        }

        foreach (var item in due)
            item.Callback(item.State);
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new TestTimer(this, callback, state, dueTime, period, GetUtcNow());
        lock (_gate)
            _timers.Add(timer);
        return timer;
    }

    private void RemoveTimer(TestTimer timer)
    {
        lock (_gate)
            _timers.Remove(timer);
    }

    internal sealed class TestTimer : ITimer
    {
        private readonly TestTimeProvider _owner;
        private DateTimeOffset? _nextDue;
        private TimeSpan _period;
        private bool _disposed;

        public TestTimer(
            TestTimeProvider owner,
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period,
            DateTimeOffset now)
        {
            _owner = owner;
            Callback = callback;
            State = state;
            Change(dueTime, period, now);
        }

        public TimerCallback Callback { get; }

        public object? State { get; }

        public bool IsDue(DateTimeOffset now) =>
            !_disposed && _nextDue.HasValue && now >= _nextDue.Value;

        public void AdvanceNext(DateTimeOffset now)
        {
            if (_disposed)
            {
                _nextDue = null;
                return;
            }

            _nextDue = _period == Timeout.InfiniteTimeSpan || _period <= TimeSpan.Zero
                ? null
                : now + _period;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) =>
            Change(dueTime, period, _owner.GetUtcNow());

        private bool Change(TimeSpan dueTime, TimeSpan period, DateTimeOffset now)
        {
            if (_disposed)
                return false;

            _period = period;
            _nextDue = dueTime == Timeout.InfiniteTimeSpan
                ? null
                : now + (dueTime < TimeSpan.Zero ? TimeSpan.Zero : dueTime);
            return true;
        }

        public void Dispose()
        {
            _disposed = true;
            _nextDue = null;
            _owner.RemoveTimer(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
