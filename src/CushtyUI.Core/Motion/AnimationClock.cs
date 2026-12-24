using System.Diagnostics;

namespace CushtyUI.Motion;

/// <summary>
/// The single time source for animation. Time is seconds as a double since the clock's epoch.
/// Both the application side (stamping commands) and the presentation side (sampling springs)
/// read the same clock, so animations are independent of when frames happen to run.
/// </summary>
public abstract class AnimationClock
{
    /// <summary>The time now, in seconds since the clock started.</summary>
    public abstract double Now { get; }

    /// <summary>Converts a <see cref="Stopwatch"/> timestamp into this clock's time base.</summary>
    public abstract double FromStopwatchTimestamp(long timestamp);
}

/// <summary>Real-time monotonic clock backed by <see cref="Stopwatch"/>. Thread-safe.</summary>
public sealed class SystemAnimationClock : AnimationClock
{
    private readonly long _epoch = Stopwatch.GetTimestamp();
    private static readonly double TickToSeconds = 1.0 / Stopwatch.Frequency;

    /// <inheritdoc/>
    public override double Now => (Stopwatch.GetTimestamp() - _epoch) * TickToSeconds;

    /// <inheritdoc/>
    public override double FromStopwatchTimestamp(long timestamp) => (timestamp - _epoch) * TickToSeconds;
}

/// <summary>Deterministic clock for tests and offline rendering. Advanced explicitly.</summary>
public sealed class ManualAnimationClock(double start = 0) : AnimationClock
{
    private double _now = start;

    /// <inheritdoc/>
    public override double Now => Volatile.Read(ref _now);

    /// <summary>Sets the time, in seconds.</summary>
    public void Set(double time) => Volatile.Write(ref _now, time);

    /// <summary>Moves the time on by <paramref name="seconds"/>.</summary>
    public void Advance(double seconds) => Set(_now + seconds);

    /// <summary>The time now, whatever the timestamp: this clock doesn't follow the real one.</summary>
    public override double FromStopwatchTimestamp(long timestamp) => _now;
}
