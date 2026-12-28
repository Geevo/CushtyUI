using System.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Platform.Pacing;

namespace CushtyUI.Tests;

// How long before a refresh a compositor needs a frame is learnt from late ones. A late frame with a late one ahead of
// it was taken as held back by it, so once every frame was late the margin never grew: a 60 Hz laptop showed 36 a
// second for good, in about half its runs.
public class CompositorMarginTests
{
    private static readonly long Millisecond = Stopwatch.Frequency / 1000;
    private static readonly long Refresh = Stopwatch.Frequency / 60;

    // Frames submitted as early as the margin says, to a compositor that shows each at the first refresh it can make
    // and one a refresh, too few for the margin to narrow again (2 s of them). Returns how many of the last hundred
    // were late.
    private static int LateOfTheLastHundred(ref CompositorMargin margin, long needs, int frames)
    {
        long shownBefore = 1000 * Refresh;
        int late = 0;
        bool behindLate = false;
        for (int i = 0; i < frames; i++)
        {
            long target = shownBefore + Refresh;
            long submitted = target - margin.Ticks;
            long shown = target;
            while (shown < submitted + needs)
            {
                shown += Refresh;
            }

            // Behind a late one, what this frame aimed at is taken.
            long before = behindLate ? target : shownBefore;
            behindLate = margin.Shown(target, submitted, margin.Ticks, before, shown, Refresh);
            late += behindLate && i >= frames - 100 ? 1 : 0;
            shownBefore = shown;
        }

        return late;
    }

    [Test]
    public async Task FramesThatAreAllLateWidenTheMarginUntilTheyArent()
    {
        var margin = new CompositorMargin();
        int late = LateOfTheLastHundred(ref margin, needs: 35 * Millisecond, frames: 140);

        await Assert.That(late).IsEqualTo(0);
        await Assert.That(margin.Ticks).IsGreaterThanOrEqualTo(35 * Millisecond);
    }

    // The frame in flight as a window is minimised is shown when the window is, seconds after its submit. Taken as a
    // late one, it widened the margin to a refresh, and no frame after it was aimed at one.
    [Test]
    public async Task AFrameHeldWhileTheWindowWasHiddenTeachesNothing()
    {
        var margin = new CompositorMargin();
        long before = margin.Ticks, target = 1000 * Refresh;
        long shown = target + (3 * Stopwatch.Frequency);
        bool late = margin.Shown(target, target - before, before, target - Refresh, shown, Refresh);

        await Assert.That(late).IsFalse();
        await Assert.That(margin.Ticks).IsEqualTo(before);
    }

    // Widened by 1 ms a late frame, a compositor needing 35 ms cost 35 late frames in each process before the margin
    // reached it (16 of the first 49 of a spring at 60 Hz, KWin on a UHD 620); now 7, the first of them taking it past
    // a refresh, where the pacer stops aiming frames at one.
    [Test]
    public async Task ACompositorNeedingTwoRefreshesIsLearntInAFewLateFrames()
    {
        var margin = new CompositorMargin();
        int late = LateOfTheLastHundred(ref margin, needs: 35 * Millisecond, frames: 100); // all of them

        await Assert.That(late).IsLessThanOrEqualTo(7);
        await Assert.That(margin.Ticks).IsGreaterThanOrEqualTo(35 * Millisecond);
    }

    // One frame the compositor held long, as KWin at 240 Hz once did with a frame submitted 11 ms ahead, may double the
    // margin, no more.
    [Test]
    public async Task OneOutlierAtMostDoublesTheMargin()
    {
        var margin = new CompositorMargin();
        long started = margin.Ticks;
        long refresh = Stopwatch.Frequency / 240;
        long target = 1000 * refresh;
        margin.Shown(target, target - started, started, target - refresh, target + (4 * refresh), refresh);

        await Assert.That(margin.Ticks).IsEqualTo(2 * started);
    }

    [Test]
    public async Task FramesHeldBackByOneLateFrameLeaveTheMarginAlone()
    {
        var margin = new CompositorMargin();
        long started = margin.Ticks;
        long target = 1000 * Refresh;
        for (int i = 0; i < 3; i++)
        {
            margin.Shown(target, target - started, started, target, target + Refresh, Refresh);
            target += Refresh;
        }

        await Assert.That(margin.Ticks).IsEqualTo(started);
    }

    [Test]
    public async Task AFrameWhoseWorkRanOverLeavesTheMarginAlone()
    {
        var margin = new CompositorMargin();
        long started = margin.Ticks;
        long target = 1000 * Refresh;
        margin.Shown(target, target - (started / 2), started, target - Refresh, target + Refresh, Refresh);

        await Assert.That(margin.Ticks).IsEqualTo(started);
    }
}
