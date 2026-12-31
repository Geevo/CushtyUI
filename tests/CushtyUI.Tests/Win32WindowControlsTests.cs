using System.Runtime.InteropServices;
using CushtyUI.Platform;
using CushtyUI.Platform.Win32;

namespace CushtyUI.Tests;

// What the app asks of its own window on user32: states, full screen included, bounds, kept on top, the buttons it
// has, the screen it is on and a close as the session ends, each on a real window and read back.
[NotInParallel("windows")]
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public partial class Win32WindowControlsTests
{
    private const int StyleIndex = -16;
    private const uint MinimizeBox = 0x00020000, MaximizeBox = 0x00010000;
    private const uint QueryEndSession = 0x0011;

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLong(nint window, int index);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint window, uint which);

    private static Win32Window Open(WindowFrame frame, WindowBounds placement)
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Windows only");
        }

        var window = new Win32Window("controls test", placement, true, frame, false);
        window.Show();
        Drain();
        return window;
    }

    private static List<PlatformEvent> Drain()
    {
        var events = new List<PlatformEvent>();
        while (Win32Window.PollAny(out PlatformEvent platformEvent))
        {
            events.Add(platformEvent);
        }

        return events;
    }

    [Test]
    [Arguments(WindowFrame.System)]
    [Arguments(WindowFrame.Custom)]
    [Arguments(WindowFrame.None)]
    public async Task EachStateIsTakenAndLeftAndTheBoundsComeBack(WindowFrame frame)
    {
        using Win32Window window = Open(frame, new WindowBounds(200, 150, 640, 400));
        WindowBounds opened = window.Bounds;
        await Assert.That(opened).IsEqualTo(new WindowBounds(200, 150, 640, 400));

        window.SetState(WindowState.FullScreen);
        Drain();
        ScreenInfo screen = window.Screen;
        await Assert.That(window.State).IsEqualTo(WindowState.FullScreen);
        await Assert.That(window.Bounds.Width).IsEqualTo(screen.Bounds!.Value.Width);
        await Assert.That(window.RestoredBounds).IsEqualTo(opened);

        window.SetState(WindowState.Maximized);
        Drain();
        await Assert.That(window.State).IsEqualTo(WindowState.Maximized);
        await Assert.That(window.Bounds.Width).IsLessThanOrEqualTo(screen.WorkArea!.Value.Width);

        window.SetState(WindowState.Normal);
        Drain();
        await Assert.That(window.State).IsEqualTo(WindowState.Normal);
        await Assert.That(window.Bounds).IsEqualTo(opened);

        window.SetState(WindowState.Minimized);
        Drain();
        await Assert.That(window.State).IsEqualTo(WindowState.Minimized);
        window.SetState(WindowState.Normal);
        Drain();
        await Assert.That(window.Bounds).IsEqualTo(opened);
    }

    [Test]
    public async Task BoundsSetWhileMaximisedAreWhereItGoesBack()
    {
        using Win32Window window = Open(WindowFrame.System, new WindowBounds(200, 150, 640, 400));
        window.SetBounds(new WindowBounds(260, 180, 500, 300));
        Drain();
        await Assert.That(window.Bounds).IsEqualTo(new WindowBounds(260, 180, 500, 300));

        window.SetState(WindowState.Maximized);
        Drain();
        window.SetBounds(new WindowBounds(300, 200, 420, 280));
        window.SetState(WindowState.Normal);
        Drain();
        await Assert.That(window.Bounds).IsEqualTo(new WindowBounds(300, 200, 420, 280));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AWindowOpenedByOneKeptOnTopIsAboveIt(bool modal)
    {
        using Win32Window owner = Open(WindowFrame.System, new WindowBounds(200, 150, 640, 400));
        owner.SetTopMost(true);
        using var window = new Win32Window("owned test", new WindowBounds(300, 250, 320, 200));
        window.SetParent(owner, modal);
        window.Show();
        Drain();

        await Assert.That(IsAbove(window.NativeHandle, owner.NativeHandle)).IsTrue();

        owner.SetTopMost(false);
        await Assert.That(window.TopMost).IsFalse();
        await Assert.That(IsAbove(window.NativeHandle, owner.NativeHandle)).IsTrue();
        window.SetParent(null, modal: false);
    }

    private static bool IsAbove(nint window, nint other)
    {
        const uint NextBelow = 2; // GW_HWNDNEXT
        for (nint below = window; below != 0; below = GetWindow(below, NextBelow))
        {
            if (below == other)
            {
                return true;
            }
        }

        return false;
    }

    [Test]
    public async Task KeptOnTopAndTheButtonsLeftOutAreTheWindowsStyle()
    {
        using Win32Window window = Open(WindowFrame.System, new WindowBounds(null, null, 640, 400));
        window.SetTopMost(true);
        await Assert.That(window.TopMost).IsTrue();
        window.SetTopMost(false);
        await Assert.That(window.TopMost).IsFalse();

        window.SetButtons(minimize: false, maximize: true);
        uint style = (uint)GetWindowLong(window.NativeHandle, StyleIndex);
        await Assert.That((style & MinimizeBox) == 0 && (style & MaximizeBox) != 0).IsTrue();
        window.RequestAttention(); // flashes the task bar button: nothing to read back but that it doesn't fail
    }

    // WM_QUERYENDSESSION is answered after the app has heard it, with what it answered.
    [Test]
    public async Task TheSessionEndingAsksTheAppAndWaitsForItsAnswer()
    {
        using Win32Window window = Open(WindowFrame.System, new WindowBounds(null, null, 640, 400));
        var heard = new List<CloseReason>();
        WindowHooks.ModalPump = _ =>
        {
            foreach (PlatformEvent platformEvent in Drain())
            {
                if (platformEvent.Kind == PlatformEventKind.CloseRequested)
                {
                    heard.Add(platformEvent.CloseReason);
                    window.AnswerClose(closing: false);
                }
            }
        };
        try
        {
            nint logOff = unchecked((nint)0x80000000u);
            nint answer = SendMessage(window.NativeHandle, QueryEndSession, 0, logOff);
            await Assert.That(answer).IsEqualTo(0); // kept open: the session waits
            await Assert.That(heard.SequenceEqual([CloseReason.LogOff])).IsTrue();
        }
        finally
        {
            WindowHooks.ModalPump = null;
        }
    }

    [Test]
    public async Task AWindowWithNoFrameHasNone()
    {
        using Win32Window window = Open(WindowFrame.None, new WindowBounds(200, 150, 640, 400));
        await Assert.That(window.Bounds).IsEqualTo(new WindowBounds(200, 150, 640, 400));
        (int width, int height) = window.PixelSize;
        await Assert.That(width).IsEqualTo((int)MathF.Round(640 * window.Scale));
        await Assert.That(height).IsEqualTo((int)MathF.Round(400 * window.Scale));
    }
}
