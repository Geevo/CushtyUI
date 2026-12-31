using CushtyUI.Hosting;
using CushtyUI.Platform.Pacing;
using CushtyUI.Rendering;

namespace CushtyUI.Tests;

// On Windows frames are presented without waiting for a vertical blank, and DWM's timing is what keeps them to one a
// refresh: a second frame for a refresh already taken would replace the first unseen. The refresh a frame was booked
// for and the one the next would make are each worked out from the vertical blank DWM gave at the time, so the same
// refresh comes out a few ticks apart; compared exactly, the next frame aimed at the refresh just taken, and scrolling
// a list at 240 Hz lost one frame in eleven.
public class FramePacingTests
{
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
