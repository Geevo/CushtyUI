using System.Diagnostics;

namespace GpuCs.Platform.Sdl3;

/// <summary>
/// How long before a refresh the compositor needs a frame for that refresh to show it, learnt from when frames were
/// shown. It widens by 1 ms for a late frame and narrows by 0.25 ms after 2 s without one, 1 to 50 ms. Times are
/// <see cref="Stopwatch"/> ticks.
/// </summary>
internal struct CompositorMargin()
{
    private static readonly long Millisecond = Stopwatch.Frequency / 1000;
    private static readonly long Least = Millisecond;
    private static readonly long Most = 50 * Millisecond; // a compositor three refreshes deep at 60 Hz

    // A late frame can hold back those already on their way behind it, never this many.
    private const int HeldBackAtMost = 4;

    private long _lastLate; // or when it last narrowed
    private int _lateInARow;

    public long Ticks { get; private set; } = 3 * Millisecond;

    /// <summary>
    /// A paced frame meant for the refresh at <paramref name="target"/> was shown at <paramref name="shown"/>, the one
    /// before it at <paramref name="shownBefore"/>. Returns whether it was late.
    /// </summary>
    public bool Shown(long target, long submitted, long marginThen, long shownBefore, long shown, long refresh)
    {
        if (shown - target <= refresh / 2)
        {
            _lateInARow = 0;
            if (shown - _lastLate >= 2 * Stopwatch.Frequency)
            {
                Ticks = Math.Max(Ticks - (Millisecond / 4), Least);
                _lastLate = shown;
            }

            return false;
        }

        _lastLate = shown;
        _lateInARow++;

        // The compositor needed it earlier only if it was submitted on schedule (one whose work ran over was late for
        // that, which the work's peak takes in) and wasn't held back by a late frame ahead of it. Each of a long run
        // of late frames has one ahead of it, so a run is the margin's doing: taken as held back, every frame stayed
        // late for good, 36 a second at 60 Hz (KWin on a UHD 620, which needed 35 ms and was left at 4 to 9). Setting
        // the margin straight past the late frame's slack trusted one outlier: KWin at 240 Hz once missed a frame
        // submitted 11 ms ahead, and the margin stayed 12 ms for the rest of the run.
        bool onSchedule = target - submitted >= marginThen;
        bool heldBack = shownBefore >= target - (refresh / 2) && _lateInARow <= HeldBackAtMost;
        if (onSchedule && !heldBack)
        {
            Ticks = Math.Min(Ticks + Millisecond, Most);
        }

        return true;
    }
}
