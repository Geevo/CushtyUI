namespace CushtyUI.Motion;

/// <summary>
/// Deterministic clock for tests and offline rendering. Advanced explicitly, and what waits on it
/// (<c>Task.Delay(span, clock)</c>, a <see cref="PeriodicTimer"/>) carries on as it passes the time waited for.
/// </summary>
public sealed class ManualAnimationClock(double start = 0) : AnimationClock
{
    private readonly DateTimeOffset _epoch = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(start);
    private readonly Lock _lock = new();
    private readonly List<ManualTimer> _timers = []; // those that are set; under _lock, as any thread may wait
    private double _now = start;

    /// <inheritdoc/>
    public override double Now => Volatile.Read(ref _now);

    /// <summary>Sets the time, in seconds, and runs the timers due by then on this thread.</summary>
    public void Set(double time)
    {
        Volatile.Write(ref _now, time);
        while (TakeDue() is { } timer)
        {
            timer.Run();
        }
    }

    /// <summary>Moves the time on by <paramref name="seconds"/>.</summary>
    public void Advance(double seconds) => Set(_now + seconds);

    /// <summary>The time now, whatever the timestamp: this clock doesn't follow the real one.</summary>
    public override double FromStopwatchTimestamp(long timestamp) => _now;

    /// <inheritdoc/>
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <inheritdoc/>
    public override long GetTimestamp() => (long)(Now * TimeSpan.TicksPerSecond);

    /// <summary>The date and time this clock was made, and what has passed on it since.</summary>
    public override DateTimeOffset GetUtcNow() => _epoch + TimeSpan.FromSeconds(Now);

    /// <summary>A timer that runs as the clock is moved past its time, on the thread that moves it.</summary>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>
    /// Whether something waits for this clock to move. A cancellation's time limit isn't a wait: what it limits is.
    /// </summary>
    internal bool IsAwaited
    {
        get
        {
            lock (_lock)
            {
                foreach (ManualTimer timer in _timers)
                {
                    if (timer.IsAwaited)
                    {
                        return true;
                    }
                }

                return false;
            }
        }
    }

    /// <summary>When the next timer is due; infinity when none is set.</summary>
    internal double NextDue
    {
        get
        {
            lock (_lock)
            {
                double next = double.PositiveInfinity;
                foreach (ManualTimer timer in _timers)
                {
                    next = Math.Min(next, timer.Due);
                }

                return next;
            }
        }
    }

    // The timer due first, if one is due by now, set again for its next turn or not at all.
    private ManualTimer? TakeDue()
    {
        lock (_lock)
        {
            ManualTimer? first = null;
            foreach (ManualTimer timer in _timers)
            {
                if (timer.Due <= _now && (first is null || timer.Due < first.Due))
                {
                    first = timer;
                }
            }

            if (first is null)
            {
                return null;
            }

            if (first.Period > 0)
            {
                first.Due += first.Period;
            }
            else
            {
                _timers.Remove(first);
            }

            return first;
        }
    }

    private sealed class ManualTimer(ManualAnimationClock clock, TimerCallback callback, object? state) : ITimer
    {
        private bool _disposed;

        /// <summary>When it runs next, on the clock.</summary>
        public double Due { get; set; }

        /// <summary>Seconds from one run to the next; 0 when it runs once.</summary>
        public double Period { get; private set; }

        public bool IsAwaited { get; } = state is not CancellationTokenSource;

        // An await that began on the app's thread goes through its queue, as after a real timer, rather than carrying
        // on in the middle of whatever moved the clock.
        public void Run()
        {
            SynchronizationContext? context = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                callback(state);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(context);
            }
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._lock)
            {
                if (_disposed)
                {
                    return false;
                }

                clock._timers.Remove(this);
                Period = Math.Max(0, period.TotalSeconds);
                if (dueTime != Timeout.InfiniteTimeSpan)
                {
                    Due = clock.Now + dueTime.TotalSeconds;
                    clock._timers.Add(this);
                }

                return true;
            }
        }

        public void Dispose()
        {
            lock (clock._lock)
            {
                _disposed = true;
                clock._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
