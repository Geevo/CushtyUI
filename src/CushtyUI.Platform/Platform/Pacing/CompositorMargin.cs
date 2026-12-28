using System.Diagnostics;

namespace CushtyUI.Platform.Pacing;

/// <summary>
/// How long before a refresh the compositor needs a frame for that refresh to show it, learnt from when frames were
/// shown. A late frame widens it to what that frame showed the compositor needed, by 1 ms at least and at most to
/// twice it or a refresh; 2 s without one narrows it by 0.25 ms, and a frame shown sooner after its submit than the
/// margin, alone in flight, narrows it to that; 1 to 50 ms. Times are <see cref="Stopwatch"/> ticks.
/// </summary>
internal struct CompositorMargin()
{
    private static readonly long Millisecond = Stopwatch.Frequency / 1000;
    private static readonly long Least = Millisecond;
    private static readonly long Most = 50 * Millisecond; // a compositor three refreshes deep at 60 Hz

    // A late frame can hold back those already on their way behind it, never this many.
    private const int HeldBackAtMost = 4;

    // Longer than this from submit to screen, the window was hidden meanwhile: it says nothing of the compositor.
    private static readonly long Hidden = Stopwatch.Frequency / 2;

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

        if (shown - submitted > Hidden)
        {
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
            // It missed the refresh before the one that showed it, so the compositor needed more than the time from
            // its submit to that refresh. Widened by 1 ms a late frame, KWin on a UHD 620 needing 35 ms took 30 late
            // frames to learn, in each process (16 of a 49-frame spring). Doubling at most, or a refresh, keeps one
            // outlier's say: a margin of a refresh is enough for frames to stop aiming at one, and the next frame alone
            // in flight brings it back (Bound).
            long missed = shown - refresh - submitted + Millisecond;
            long most = Math.Max(2 * Ticks, refresh);
            Ticks = Math.Min(Math.Clamp(missed, Ticks + Millisecond, Math.Max(most, Ticks + Millisecond)), Most);
        }

        return true;
    }

    /// <summary>
    /// A frame alone in flight was shown <paramref name="submitToShown"/> after its submit: the compositor needed no
    /// more than that.
    /// </summary>
    public void Bound(long submitToShown)
    {
        if (submitToShown < Ticks)
        {
            Ticks = Math.Max(submitToShown, Least);
        }
    }
}
