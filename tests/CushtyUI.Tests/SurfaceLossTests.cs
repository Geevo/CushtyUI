using System.Diagnostics;
using System.Runtime.Versioning;
using CushtyUI.Compositing;
using CushtyUI.Motion;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Platform.Win32;
using CushtyUI.Rendering;

namespace CushtyUI.Tests;

/// <summary>
/// A window whose surface goes while its app runs on, as an Android activity's does when another app is in front:
/// nothing draws into it once it's taken, and the next one is drawn into on the same device.
/// </summary>
[NotInParallel("windows")]
[SupportedOSPlatform("windows")]
public class SurfaceLossTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static bool Presents(RenderLoop loop, (int Width, int Height) size)
    {
        long start = Stopwatch.GetTimestamp();
        while (loop.PresentedPixelSize != size && Stopwatch.GetElapsedTime(start) < Patience)
        {
            Thread.Sleep(5);
        }

        return loop.PresentedPixelSize == size;
    }

    private static Win32Window Open(int width, int height) =>
        new("surface test", new WindowBounds(null, null, width, height), true, WindowFrame.System, false);

    [Test]
    public async Task ALoopStopsDrawingWhenItsSurfaceIsTakenAndDrawsIntoTheNext()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Vulkan on Windows only");
        }

        DefaultRendererTests.NeedsVulkan();
        using Win32Window second = Open(500, 300);
        Win32Window first = Open(400, 240);
        var queue = new CommandQueue();
        var snapshot = new PresentationSnapshot();
        var clock = new SystemAnimationClock();
        var ui = new UiContext(queue, snapshot, clock);
        var options = new DesktopOptions { Renderer = RendererBackend.Vulkan };
        var loop = new RenderLoop(queue, snapshot, clock, first.GetNativeSurface(), options, null);
        (int width, int height) = first.PixelSize;
        loop.Begin(width, height);
        loop.WaitUntilReady();
        WindowEvents.Resize(ui, width, height, first.Scale, 0);
        ui.Commit();
        bool drewFirst = Presents(loop, first.PixelSize);

        bool taken = loop.TakeSurface(Patience);
        long framesWhenTaken = loop.Stats.FramesRendered;
        first.Dispose();
        ui.SetBackground(new ColorF(1, 0, 0));
        ui.Commit();
        Thread.Sleep(50); // long enough for a frame, had it been drawn
        long framesWithout = loop.Stats.FramesRendered;

        loop.GiveSurface(second.GetNativeSurface());
        bool drewSecond = Presents(loop, second.PixelSize);
        int losses = loop.Stats.DeviceLosses;
        bool stopped = loop.Stop(Patience);
        queue.Dispose(); // as closing the window does, which can be before its surface goes
        bool takenOnceOver = loop.TakeSurface(TimeSpan.Zero);

        await Assert.That(loop.Error).IsNull();
        await Assert.That(drewFirst).IsTrue();
        await Assert.That(taken).IsTrue();
        await Assert.That(framesWithout).IsEqualTo(framesWhenTaken);
        await Assert.That(drewSecond).IsTrue();
        await Assert.That(losses).IsEqualTo(0);
        await Assert.That(stopped && takenOnceOver).IsTrue();
    }
}
