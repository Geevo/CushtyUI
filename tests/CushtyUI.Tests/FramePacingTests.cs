using System.Diagnostics;
using System.Runtime.InteropServices;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Platform.Pacing;
using CushtyUI.Rendering;

namespace CushtyUI.Tests;

// On Windows frames are presented without waiting for a vertical blank, and DWM's timing is what keeps them to one a
// refresh: a second frame for a refresh already taken would replace the first unseen. The refresh a frame was booked
// for and the one the next would make are each worked out from the vertical blank DWM gave at the time, so the same
// refresh comes out a few ticks apart; compared exactly, the next frame aimed at the refresh just taken, and scrolling
// a list at 240 Hz lost one frame in eleven.
public partial class FramePacingTests
{
    [LibraryImport("user32.dll")] private static partial nint GetDesktopWindow();

    private const long Period = 41_667; // 240 Hz on a 10 MHz clock
    private const long VBlank = 1_000_000;

    [Test]
    [Arguments("fifo", PresentPacing.Fifo)]
    [Arguments("FIFO", PresentPacing.Fifo)]
    [Arguments("Mailbox", PresentPacing.Mailbox)]
    [Arguments("", null)]
    [Arguments(null, null)]
    [Arguments("vsync", null)]
    public async Task ThePacingSettingIsReadInAnyCase(string? value, PresentPacing? named)
    {
        await Assert.That(PacingSetting.Parse(value)).IsEqualTo(named);
    }

    // Read in more than one place, the variable meant one thing to the renderer and another to the pacing.
    [Test]
    public async Task ThePacingSettingIsReadInOnePlace()
    {
        string src = Path.Combine(Repository.RootOrSkip(), "src");
        string obj = $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}";
        IEnumerable<string?> readers = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains(obj))
            .Where(file => File.ReadAllText(file).Contains("GetEnvironmentVariable(\"CUSHTY_PACING\")"))
            .Select(Path.GetFileName);

        await Assert.That(string.Join(' ', readers)).IsEqualTo("PacingSetting.cs");
    }

    [Test]
    public async Task AFrameIsMadeForTheFirstRefreshItCanReach()
    {
        await Assert.That(DwmFramePacing.Target(VBlank + 10, 0, VBlank, Period)).IsEqualTo(VBlank + Period);
        await Assert.That(DwmFramePacing.Target(VBlank - 10, 0, VBlank, Period)).IsEqualTo(VBlank);
    }

    [Test]
    public async Task ARefreshAFrameWasAlreadyPresentedForIsNotMadeForAgain()
    {
        long taken = VBlank + Period;
        await Assert.That(DwmFramePacing.Target(VBlank + 10, taken, VBlank, Period)).IsEqualTo(taken + Period);
    }

    [Test]
    public async Task TheSameRefreshWorkedOutFromAnotherVBlankIsStillTaken()
    {
        // Booked from an earlier reading, three ticks short of the refresh this reading puts it at.
        long taken = VBlank + Period - 3;
        await Assert.That(DwmFramePacing.Target(VBlank + 10, taken, VBlank, Period)).IsEqualTo(taken + Period);

        // A refresh after the one taken is the frame's own.
        await Assert.That(DwmFramePacing.Target(VBlank + Period + 10, VBlank + Period, VBlank, Period))
            .IsEqualTo(VBlank + (2 * Period));
    }

    // A window in front is shown without being composed, so a wrong answer stays the newest for up to half a second:
    // frames aimed by it drift until a refresh goes by without one.
    [Test]
    public async Task OneOddAnswerAboutTheRefreshIsNotGoneBy()
    {
        var beat = new RefreshBeat();
        beat.Hear(VBlank, Period);

        // A hundred and six refreshes on, the next answer has them a twentieth too long and is a fifth of one out.
        long odd = VBlank + (106 * Period) + (Period / 5);
        beat.Hear(odd, Period * 105 / 100);
        beat.Hear(odd, Period * 105 / 100);

        int missed = 0;
        long taken = odd;
        for (int frame = 0; frame < 90; frame++)
        {
            long aimed = DwmFramePacing.Target(taken + 10, taken, beat.Time, beat.Period);
            missed += (int)Math.Round((aimed - taken) / (double)Period) - 1;
            taken = aimed;
        }

        await Assert.That(missed).IsEqualTo(0);
        await Assert.That((taken - VBlank) % Period).IsEqualTo(0);

        // The next right one is gone by, however much later.
        beat.Hear(VBlank + (200 * Period) + 3, Period - 1);
        await Assert.That(beat.Time).IsEqualTo(VBlank + (200 * Period) + 3);
        await Assert.That(beat.Period).IsEqualTo(Period - 1);
    }

    // Several wrong answers in a row, two of them much the same, each after a stretch with none.
    [Test]
    public async Task ARunOfOddAnswersIsNotGoneByEither()
    {
        var beat = new RefreshBeat();
        beat.Hear(VBlank, Period);
        beat.Hear(VBlank + (36 * Period) + (Period / 10), Period + 657);
        beat.Hear(VBlank + (184 * Period) + (Period / 30), Period + 76);
        beat.Hear(VBlank + (272 * Period) + (Period / 9), Period + 80);
        beat.Hear(VBlank + (300 * Period) + (Period / 5), Period * 105 / 100);
        await Assert.That((beat.Time, beat.Period)).IsEqualTo((VBlank, Period));
    }

    // The right length, and in the wrong place: half a refresh late, or a quarter earlier than the one known.
    [Test]
    [Arguments(136.5)]
    [Arguments(-0.25)]
    public async Task ARefreshInTheWrongPlaceIsNotGoneBy(double refreshesOn)
    {
        var beat = new RefreshBeat();
        beat.Hear(VBlank, Period);
        beat.Hear(VBlank + (long)(refreshesOn * Period), Period);
        await Assert.That(beat.Time).IsEqualTo(VBlank);
        beat.Hear(VBlank + (140 * Period), Period);
        await Assert.That(beat.Time).IsEqualTo(VBlank + (140 * Period));
    }

    // Nothing was shown for so long that where the refreshes fall can't be worked out from the last.
    [Test]
    public async Task ARefreshLongAfterTheLastIsTakenAsItIs()
    {
        var beat = new RefreshBeat();
        beat.Hear(VBlank, Period);
        long later = VBlank + (5000 * Period) + (Period / 2);
        beat.Hear(later, Period);
        await Assert.That(beat.Time).IsEqualTo(later);
    }

    // Another rate picked in the settings, a laptop slowing its display to save power, or one rate a thousandth off.
    [Test]
    [Arguments(240.0, 60.0)]
    [Arguments(60.0, 240.0)]
    [Arguments(120.0, 48.0)]
    [Arguments(60.0, 59.94)]
    [Arguments(144.0, 143.98)]
    public async Task AnotherRateIsFollowedByItsSecondAnswer(double before, double after)
    {
        long old = (long)(10_000_000 / before);
        long period = (long)(10_000_000 / after);
        var beat = new RefreshBeat();
        beat.Hear(VBlank, old);
        beat.Hear(VBlank + old, old);
        beat.Hear(VBlank + old + period, period);
        beat.Hear(VBlank + old + (2 * period), period - 1);
        await Assert.That(beat.Time).IsEqualTo(VBlank + old + (2 * period));
        await Assert.That(beat.Period).IsEqualTo(period - 1);

        // Told that the display changed, by the first.
        beat.DisplayChanged();
        beat.Hear(VBlank + old + (2 * period), period - 1);
        beat.Hear(VBlank + (50 * old), old);
        await Assert.That(beat.Period).IsEqualTo(old);
    }

    // A display that waits for each frame has no steady rate to hold on to.
    [Test]
    public async Task RefreshesThatVaryAreFollowed()
    {
        var random = new Random(7);
        var beat = new RefreshBeat();
        long time = VBlank;
        int behind = 0;
        int most = 0;
        for (int refresh = 0; refresh < 2000; refresh++)
        {
            long period = random.NextInt64(Period, 5 * Period);
            time += period;
            beat.Hear(time, period);
            behind = beat.Time == time ? 0 : behind + 1;
            most = Math.Max(most, behind);
        }

        await Assert.That(most).IsLessThanOrEqualTo(8);
    }

    // Woken a little late, a frame has less than the margin left before the refresh it was made for, and is shown there
    // all the same: the next is for the very next one.
    [Test]
    public async Task AFrameHandedOverLateKeepsTheRefreshItWasMadeFor()
    {
        const long Margin = Period / 3;
        const long Aimed = VBlank + Period;

        long booked = DwmFramePacing.Booked(Aimed, Aimed - (Margin / 2), Margin, VBlank, Period);
        await Assert.That(booked).IsEqualTo(Aimed);
        await Assert.That(DwmFramePacing.Target(Aimed + 10, booked, VBlank, Period)).IsEqualTo(Aimed + Period);

        // Aimed from an earlier reading, a few ticks out, it's booked for the refresh this reading gives.
        await Assert.That(DwmFramePacing.Booked(Aimed + 3, Aimed - 10, Margin, VBlank, Period)).IsEqualTo(Aimed);
        await Assert.That(DwmFramePacing.Booked(Aimed - 3, Aimed - 10, Margin, VBlank, Period)).IsEqualTo(Aimed);

        // Past it, or made for none, it's the first refresh the margin after.
        await Assert.That(DwmFramePacing.Booked(Aimed, Aimed + 10, Margin, VBlank, Period)).IsEqualTo(Aimed + Period);
        await Assert.That(DwmFramePacing.Booked(0, Aimed - (Margin / 2), Margin, VBlank, Period))
            .IsEqualTo(Aimed + Period);
    }

    // A run of frames, each woken from half a millisecond early to one late and timed from a reading a few ticks
    // out: one is booked for every refresh, whatever the display's rate.
    [Test]
    [Arguments(60)]
    [Arguments(144)]
    [Arguments(240)]
    public async Task ARunOfFramesWokenUnevenlyTakesEveryRefresh(int hertz)
    {
        const long Millisecond = 10_000; // on a 10 MHz clock
        const long Margin = Millisecond * 3 / 2;
        const long Work = Millisecond / 3;
        const long Lead = Work + Margin;
        long period = 1000 * Millisecond / hertz;
        var random = new Random(hertz);
        long now = VBlank;
        long shown = VBlank;
        int uneven = 0;

        for (int frame = 1; frame <= 5000; frame++)
        {
            long reading = VBlank + (now - VBlank) / period * period + random.Next(-3, 4);
            long target = DwmFramePacing.Target(now + Lead, shown, reading, period);
            long woken = Math.Max(target - Lead, shown) + random.NextInt64(-Millisecond / 2, Millisecond);
            now = woken + Work;
            long booked = DwmFramePacing.Booked(target, now, Margin, reading, period);
            if (Math.Abs(booked - shown - period) > 10)
            {
                uneven++;
            }

            shown = booked;
        }

        await Assert.That(uneven).IsEqualTo(0);
    }

    // A page rendering every frame is told of a refresh it changed nothing for by a wait, and is late by as much as the
    // wait is. What the app commits meanwhile still ends it at once.
    [Test]
    [NotInParallel]
    public async Task ARefreshWithNothingNewIsWaitedForMoreCloselyThanAMillisecond()
    {
        const int Waits = 51;
        const double Asked = 1.1, Late = 0.8;
        nint window = OperatingSystem.IsWindows() ? GetDesktopWindow() : 0;
        var surface = new NativeSurface(NativeSurfaceKind.Win32, 0, window);
        using DwmFramePacing? pacing = DwmFramePacing.TryCreate(surface);
        Skip.When(pacing == null, "no desktop composition");
        using var work = new AutoResetEvent(false);
        double[] took = new double[Waits];
        for (int wait = 0; wait < Waits; wait++)
        {
            long start = Stopwatch.GetTimestamp();
            pacing.WaitFor(work, Asked / 1000);
            took[wait] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        Array.Sort(took);
        await Assert.That(took[Waits / 2]).IsBetween(Asked - 0.1, Asked + Late);

        work.Set();
        pacing.WaitFor(work, 0.04);
        await Assert.That(work.WaitOne(0)).IsFalse(); // it was the work that ended the wait, and it's taken
    }

    // A page rendering every frame has each frame ready a render after the last present, sometimes just past the
    // refresh: it still waits for its place before the next, unless it can't make one a refresh.
    [Test]
    public async Task APageIsHeldToTheRefreshWhileItsRendersFitInOne()
    {
        const long Work = Period / 8;
        await Assert.That(DwmFramePacing.KeepsUp(Work, sinceLastPresent: 0, Period)).IsTrue();
        await Assert.That(DwmFramePacing.KeepsUp(Work, sinceLastPresent: Period / 2, Period)).IsTrue();
        await Assert.That(DwmFramePacing.KeepsUp(Work, sinceLastPresent: Period, Period)).IsFalse();
        await Assert.That(DwmFramePacing.KeepsUp(Period, sinceLastPresent: 0, Period)).IsFalse();
    }
}
