using CushtyUI.Hosting;
using CushtyUI.Platform;

namespace CushtyUI.Tests;

// Dragging a window's edge on Windows, the frame of each size is presented before the window is given the size. What
// decides when is tested here; that the two reach the screen together was measured from recordings of the screen at
// 240 frames a second.
public class SizeLoopTests
{
    private static long Packed(int width, int height) => ((long)width << 32) | (uint)height;

    [Test]
    public async Task AFrameOfANewSizeWaitsForTheCompositorAndTheFirstOneDoesNot()
    {
        await Assert.That(RenderLoop.IsResize(Packed(1363, 900), 1363, 912)).IsTrue();
        await Assert.That(RenderLoop.IsResize(Packed(1363, 900), 1375, 900)).IsTrue();
        await Assert.That(RenderLoop.IsResize(Packed(1363, 900), 1363, 900)).IsFalse();
        await Assert.That(RenderLoop.IsResize(0, 1363, 900)).IsFalse(); // nothing shown yet: no wait at launch
    }

    [Test]
    public async Task TheWindowsWordOfASizeAlreadyShownIsNotDrawnAgain()
    {
        var resized = new PlatformEvent { Kind = PlatformEventKind.Resized, Width = 1363, Height = 912 };
        var exposed = new PlatformEvent { Kind = PlatformEventKind.Exposed, Width = 1363, Height = 912 };
        var pointer = new PlatformEvent { Kind = PlatformEventKind.PointerMove, Width = 1363, Height = 912 };
        var inset = new PlatformEvent { Kind = PlatformEventKind.Resized, Width = 1343, Height = 892, Inset = 10 };

        await Assert.That(DesktopLoop.ShownAlready(in resized, (1363, 912))).IsTrue();
        await Assert.That(DesktopLoop.ShownAlready(in exposed, (1363, 912))).IsTrue();
        await Assert.That(DesktopLoop.ShownAlready(in inset, (1363, 912))).IsTrue(); // the frame includes the margin
        // The frame on screen is of the size before: this one is the first the app hears of it.
        await Assert.That(DesktopLoop.ShownAlready(in resized, (1363, 900))).IsFalse();
        await Assert.That(DesktopLoop.ShownAlready(in exposed, (1363, 900))).IsFalse();
        await Assert.That(DesktopLoop.ShownAlready(in pointer, (1363, 912))).IsFalse();
    }
}
