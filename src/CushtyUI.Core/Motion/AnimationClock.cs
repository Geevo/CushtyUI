using System.Diagnostics;

namespace CushtyUI.Motion;

/// <summary>
/// The single time source for animation. Time is seconds as a double since the clock's epoch.
/// Both the application side (stamping commands) and the presentation side (sampling springs)
/// read the same clock, so animations are independent of when frames happen to run.
/// <para>
/// It is a <see cref="TimeProvider"/>, so what waits in .NET's own calls can wait on it:
/// <c>await Task.Delay(TimeSpan.FromSeconds(5), Context.Clock)</c> is five seconds of the app's time, in a window, a
/// test and a recording alike.
/// </para>
/// </summary>
public abstract class AnimationClock : TimeProvider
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
