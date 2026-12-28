using CushtyUI.Hosting;
using CushtyUI.Platform.Pacing;
using CushtyUI.Platform.Sdl3;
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
