using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Platform.Sdl3;
using GpuCs.UI;

namespace GpuCs.Tests;

// A window opens maximized or at a position the app saved, and says where it goes back to when restored, for the app
// to save as it closes: the size it was opened with while maximized, the size it is given otherwise.
public class WindowPlacementTests
{
    private sealed class BlankApp : ComponentApp<SubMsg>
    {
        protected override void Render()
        {
            Text("Files");
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
        }
    }

    private const ulong Second = 1_000_000_000;

    [Test]
    public async Task AWindowOpenedMaximizedRestoresToTheSizeAndPlaceItWasGiven()
    {
        using var host = new HeadlessHost(new BlankApp(), new HeadlessOptions
        {
            Width = 800,
            Height = 600,
            State = WindowState.Maximized,
            X = 120,
            Y = 80,
            Render = false,
        });
        host.Settle();
        AppWindow window = host.Window;
        await Assert.That(window.State).IsEqualTo(WindowState.Maximized);
        await Assert.That(window.RestoredBounds).IsEqualTo(new WindowBounds(120, 80, 800, 600));

        host.Resize(1000, 700); // what a maximized window is given doesn't change where it restores to
        await Assert.That(window.RestoredBounds).IsEqualTo(new WindowBounds(120, 80, 800, 600));

        window.ToggleMaximize();
        host.Settle();
        host.Resize(640, 480);
        await Assert.That(window.State).IsEqualTo(WindowState.Normal);
        await Assert.That(window.RestoredBounds).IsEqualTo(new WindowBounds(120, 80, 640, 480));
    }

    [Test]
    public async Task AMoveAndResizeJustBeforeAMaximizeAreTheMaximizesOwn()
    {
        // As X11 can send them: the window moved and resized to fill the screen while it still reads as restored,
        // then its state changes. The bounds it restores to are those it had before.
        var tracker = new RestoredBoundsTracker(new WindowBounds(null, null, 800, 600));
        tracker.Record(new WindowBounds(100, 100, 800, 600), 1 * Second);
        tracker.Record(new WindowBounds(0, 0, 800, 600), 5 * Second);
        tracker.Record(new WindowBounds(0, 0, 1920, 1050), (5 * Second) + 10_000_000);
        tracker.LeftRestored((5 * Second) + 30_000_000);
        await Assert.That(tracker.Restored).IsEqualTo(new WindowBounds(100, 100, 800, 600));

        // A move by hand, a while before the maximize, is where it goes back to.
        tracker.Record(new WindowBounds(300, 200, 800, 600), 9 * Second);
        tracker.LeftRestored(12 * Second);
        await Assert.That(tracker.Restored).IsEqualTo(new WindowBounds(300, 200, 800, 600));
    }
}
