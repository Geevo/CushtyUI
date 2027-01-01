using System.Diagnostics;
using System.Runtime.Versioning;
using CushtyUI.Compositing;
using CushtyUI.Graphics.D3D11;
using CushtyUI.Graphics.Vulkan;
using CushtyUI.Hosting;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Platform.Win32;
using CushtyUI.Rendering;

namespace CushtyUI.Tests;

/// <summary>
/// A device made to draw a picture off screen (<c>PictureOf</c>) is kept for the next one, and let go of once the
/// window rests: an app that took one picture held it for as long as it ran.
/// </summary>
[SupportedOSPlatform("windows")]
public class SpareDeviceTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static int DevicesMade(RendererBackend backend) => backend == RendererBackend.D3D11
        ? D3D11Renderer.OffscreenDeviceCount
        : VulkanRenderer.OffscreenDeviceCount;

    private static void DrawOffScreen(RendererBackend backend)
    {
        using IRenderer renderer = RendererFactory.CreateOffscreen(backend, 64, 64);
    }

    // The frame seen after a rest was asked for may be one already on its way, drawn before the loop rested: the device
    // kept is then let go a moment later.
    private static int MadeOnceLetGo(RendererBackend backend, int made)
    {
        long start = Stopwatch.GetTimestamp();
        DrawOffScreen(backend);
        while (DevicesMade(backend) == made && Stopwatch.GetElapsedTime(start) < Patience)
        {
            Thread.Sleep(5);
            DrawOffScreen(backend);
        }

        return DevicesMade(backend) - made;
    }

    private static bool DrawsAfter(RenderLoop loop, long frames)
    {
        long start = Stopwatch.GetTimestamp();
        while (loop.Stats.FramesRendered <= frames && Stopwatch.GetElapsedTime(start) < Patience)
        {
            Thread.Sleep(5);
        }

        return loop.Stats.FramesRendered > frames;
    }

    [Test]
    [NotInParallel]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    public async Task AWindowThatRestsLetsGoOfTheDeviceKeptForPictures(RendererBackend backend)
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Win32 windows are Windows' own");
        }

        OwnRendererTests.SkipWithout(backend);
        var bounds = new WindowBounds(null, null, 400, 240);
        using var window = new Win32Window("rest test", bounds, true, WindowFrame.System, false);
        using var queue = new CommandQueue();
        var snapshot = new PresentationSnapshot();
        var clock = new SystemAnimationClock();
        var ui = new UiContext(queue, snapshot, clock);
        var options = new DesktopOptions { Renderer = backend };
        var loop = new RenderLoop(queue, snapshot, clock, window.GetNativeSurface(), options, null);
        (int width, int height) = window.PixelSize;
        loop.Begin(width, height);
        loop.WaitUntilReady();
        WindowEvents.Resize(ui, width, height, window.Scale, 0);
        ui.Commit();
        bool drew = DrawsAfter(loop, 0);

        DrawOffScreen(backend);
        int made = DevicesMade(backend);
        DrawOffScreen(backend);
        int madeForTheNext = DevicesMade(backend) - made;

        long frames = loop.Stats.FramesRendered;
        ui.Send(CompositorCommand.Trim());
        ui.SetBackground(new ColorF(1, 0, 0)); // the frame that shows it is drawn once the loop has rested
        ui.Commit();
        bool rested = DrawsAfter(loop, frames);
        int madeAfterTheRest = MadeOnceLetGo(backend, made);
        bool stopped = loop.Stop(Patience);

        await Assert.That(loop.Error).IsNull();
        await Assert.That(drew && rested && stopped).IsTrue();
        await Assert.That(madeForTheNext).IsEqualTo(0);
        await Assert.That(madeAfterTheRest).IsEqualTo(1);
    }
}
