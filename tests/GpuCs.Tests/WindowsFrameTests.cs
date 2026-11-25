using System.Runtime.InteropServices;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Platform.Sdl3;
using GpuCs.UI;

namespace GpuCs.Tests;

// A window that draws its own frame on Windows (WindowFrame.Custom) is an ordinary overlapped window to the system,
// with the whole of it the app's: Windows then draws the shadow and rounds the corners, snaps it and animates it. These
// make a real window and ask Windows (docs/windows-bringup.md has the measurements against a system window).
[NotInParallel("windows")]
public partial class WindowsFrameTests
{
    private const int GwlStyle = -16, NonClientHitTestMessage = 0x84;
    private const uint StylePopup = 0x80000000, StyleCaption = 0x00C00000, StyleThickFrame = 0x00040000;
    private const uint StyleMinimizeBox = 0x00020000, StyleMaximizeBox = 0x00010000;
    private const nint HitClient = 1, HitMaxButton = 9;

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct MonitorInfo
    {
        public uint Size;
        public Rect Monitor, Work;
        public uint Flags;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint window, int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out Rect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint window, out Rect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(nint window, ref Point point);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    private static Sdl3Window Open()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Windows only");
        }

        try
        {
            return new Sdl3Window("frame test", 640, 400, resizable: true, WindowFrame.Custom);
        }
        catch (InvalidOperationException exception)
        {
            Skip.Test("no window: " + exception.Message);
            throw;
        }
    }

    private static nint HitTest(nint window, int clientX, int clientY)
    {
        var at = new Point { X = clientX, Y = clientY };
        ClientToScreen(window, ref at);
        return SendMessage(window, NonClientHitTestMessage, 0, (at.Y << 16) | (at.X & 0xFFFF));
    }

    private static (int W, int H) OuterSize(nint window)
    {
        GetWindowRect(window, out Rect rect);
        return (rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    private static (int W, int H) ClientSize(nint window)
    {
        GetClientRect(window, out Rect rect);
        return (rect.Right, rect.Bottom);
    }

    // The client area's place and size on the screen, then the work area of the window's monitor in the same form.
    private static ((int, int, int, int) Client, (int, int, int, int) Work) ClientAndWorkArea(nint window)
    {
        GetClientRect(window, out Rect inner);
        var origin = new Point();
        ClientToScreen(window, ref origin);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(MonitorFromWindow(window, 2), ref info);
        return ((origin.X, origin.Y, inner.Right, inner.Bottom),
            (info.Work.Left, info.Work.Top, info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top));
    }

    [Test]
    public async Task ItIsAnOverlappedWindowWhoseClientAreaIsAllOfIt()
    {
        using Sdl3Window window = Open();
        nint hwnd = window.GetNativeSurface().Window;
        uint style = (uint)GetWindowLongPtr(hwnd, GwlStyle);
        // The styles that make Windows draw a shadow and corners, snap, animate and show the taskbar's menu.
        await Assert.That(style & StylePopup).IsEqualTo(0u);
        const uint Framed = StyleCaption | StyleThickFrame | StyleMinimizeBox | StyleMaximizeBox;
        await Assert.That(style & Framed).IsEqualTo(Framed);
        // And nothing of the system's frame is measured: the client area is the window.
        await Assert.That(ClientSize(hwnd)).IsEqualTo(OuterSize(hwnd));
        await Assert.That(window.PixelSize).IsEqualTo(OuterSize(hwnd));
        await Assert.That(window.Inset).IsEqualTo(0); // no margin of ours: DWM draws the shadow outside the window
    }

    [Test]
    public async Task MaximisedItFillsTheWorkAreaAndNotTheBorderBeyondIt()
    {
        using Sdl3Window window = Open();
        nint hwnd = window.GetNativeSurface().Window;
        window.Show();
        window.ToggleMaximize();
        await Assert.That(window.IsMaximized).IsTrue();
        // A window with a sizing border that is maximised overhangs the screen by that border; its client area doesn't.
        var (client, work) = ClientAndWorkArea(hwnd);
        await Assert.That(client).IsEqualTo(work);
        window.ToggleMaximize();
        await Assert.That(window.IsMaximized).IsFalse();
    }

    [Test]
    public async Task ThePointerOnTheMaximiseButtonIsWindowsOwnSoItShowsItsSnapLayouts()
    {
        using Sdl3Window window = Open();
        nint hwnd = window.GetNativeSurface().Window;
        // Nothing asked of it before the app says where its button is.
        await Assert.That(HitTest(hwnd, 560, 15)).IsEqualTo(HitClient);
        window.SetMaximizeButton(new RectF(548, 0, 46, 30));
        await Assert.That(HitTest(hwnd, 560, 15)).IsEqualTo(HitMaxButton);
        await Assert.That(HitTest(hwnd, 548, 29)).IsEqualTo(HitMaxButton);
        await Assert.That(HitTest(hwnd, 547, 15)).IsEqualTo(HitClient); // the button's own box, no wider
        await Assert.That(HitTest(hwnd, 594, 15)).IsEqualTo(HitClient);
        await Assert.That(HitTest(hwnd, 560, 31)).IsEqualTo(HitClient);
        // Its top row is the top edge's, to resize from.
        await Assert.That(HitTest(hwnd, 560, 0)).IsNotEqualTo(HitMaxButton);
    }
}
