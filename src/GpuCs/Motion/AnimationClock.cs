using System.Diagnostics;

namespace GpuCs.Motion;

/// <summary>
/// The single time source for animation. Time is seconds as a double since the clock's epoch.
/// Both the application side (stamping commands) and the presentation side (sampling springs)
/// read the same clock, so animations are independent of when frames happen to run.
/// </summary>
public abstract class AnimationClock
{
    public abstract double Now { get; }

    /// <summary>Converts a <see cref="Stopwatch"/> timestamp into this clock's time base.</summary>
    public abstract double FromStopwatchTimestamp(long timestamp);
}

/// <summary>Real-time monotonic clock backed by <see cref="Stopwatch"/>. Thread-safe.</summary>
public sealed class SystemAnimationClock : AnimationClock
{
    private readonly long _epoch = Stopwatch.GetTimestamp();
    private static readonly double s_tickToSeconds = 1.0 / Stopwatch.Frequency;

    public override double Now => (Stopwatch.GetTimestamp() - _epoch) * s_tickToSeconds;

    public override double FromStopwatchTimestamp(long timestamp) => (timestamp - _epoch) * s_tickToSeconds;
}

/// <summary>Deterministic clock for tests and offline rendering. Advanced explicitly.</summary>
public sealed class ManualAnimationClock(double start = 0) : AnimationClock
{
    private double _now = start;

    public override double Now => Volatile.Read(ref _now);

    public void Set(double time) => Volatile.Write(ref _now, time);

    public void Advance(double seconds) => Set(_now + seconds);

    public override double FromStopwatchTimestamp(long timestamp) => _now;
}
