using GpuCs.Desktop;
using GpuCs.UI;
using System.Runtime.InteropServices;
using GpuCs.Platform;
using GpuCs.Platform.Sdl3;

namespace GpuCs.Tests;

// A window that draws its own frame on Windows (WindowFrame.Custom) is an ordinary overlapped window to the system, with
// the whole of it the app's: Windows then draws the shadow and rounds the corners, snaps it and animates it. These make
// a real window and ask Windows (docs/windows-bringup.md has the measurements against a system window).
[NotInParallel("windows")]
public partial class WindowsFrameTests
{
    private const int GwlStyle = -16, WmNcHitTest = 0x84;
    private const uint WsPopup = 0x80000000, WsCaption = 0x00C00000, WsThickFrame = 0x00040000, WsMinimizeBox = 0x00020000, WsMaximizeBox = 0x00010000;
    private const nint HtClient = 1, HtMaxButton = 9;

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private unsafe struct MonitorInfo { public uint Size; public Rect Monitor, Work; public uint Flags; }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static partial nint GetWindowLongPtr(nint window, int index);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint window, out Rect rect);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetClientRect(nint window, out Rect rect);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ClientToScreen(nint window, ref Point point);
    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")] private static partial nint SendMessage(nint window, uint message, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromWindow(nint window, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    private static Sdl3Window Open()
    {
        if (!OperatingSystem.IsWindows()) Skip.Test("Windows only");
        try { return new Sdl3Window("frame test", 640, 400, resizable: true, WindowFrame.Custom); }
        catch (InvalidOperationException e) { Skip.Test("no window: " + e.Message); throw; }
    }

    private static nint HitTest(nint window, int clientX, int clientY)
    {
        var at = new Point { X = clientX, Y = clientY };
        ClientToScreen(window, ref at);
        return SendMessage(window, WmNcHitTest, 0, (nint)((at.Y << 16) | (at.X & 0xFFFF)));
    }

    private static (int W, int H) OuterSize(nint window) { GetWindowRect(window, out Rect r); return (r.Right - r.Left, r.Bottom - r.Top); }

    private static (int W, int H) ClientSize(nint window) { GetClientRect(window, out Rect r); return (r.Right, r.Bottom); }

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
        await Assert.That(style & WsPopup).IsEqualTo(0u);
        await Assert.That(style & (WsCaption | WsThickFrame | WsMinimizeBox | WsMaximizeBox)).IsEqualTo(WsCaption | WsThickFrame | WsMinimizeBox | WsMaximizeBox);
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
        await Assert.That(HitTest(hwnd, 560, 15)).IsEqualTo(HtClient);
        window.SetMaximizeButton(new RectF(548, 0, 46, 30));
        await Assert.That(HitTest(hwnd, 560, 15)).IsEqualTo(HtMaxButton);
        await Assert.That(HitTest(hwnd, 548, 29)).IsEqualTo(HtMaxButton);
        await Assert.That(HitTest(hwnd, 547, 15)).IsEqualTo(HtClient); // the button's own box, no wider
        await Assert.That(HitTest(hwnd, 594, 15)).IsEqualTo(HtClient);
        await Assert.That(HitTest(hwnd, 560, 31)).IsEqualTo(HtClient);
        await Assert.That(HitTest(hwnd, 560, 0)).IsNotEqualTo(HtMaxButton); // its top row is the top edge's, to resize from
    }
}

// Files and text dragged in from other apps need OLE, which needs a single-threaded apartment, and .NET's main thread is a
// multi-threaded one unless Main says otherwise (an app of top-level statements can't): SDL then falls back to the old
// WM_DROPFILES, which says nothing while the pointer is over the window and gives no position at the drop, so every drop
// landed at (0, 0). DesktopHost.Run runs the loop on an apartment thread of its own.
[NotInParallel("windows")]
public class WindowsLoopTests
{
    private sealed class ApartmentApp : DesktopApp
    {
        public ApartmentState Apartment = ApartmentState.Unknown;
        public int Starts;
        public override void OnStart(UiContext ui)
        {
            Apartment = Thread.CurrentThread.GetApartmentState();
            Starts++;
            ui.Quit();
        }
    }

    [Test]
    public async Task TheWindowsLoopRunsInASingleThreadedApartmentWhateverThreadStartsIt()
    {
        if (!OperatingSystem.IsWindows()) { Skip.Test("Windows only"); return; }
        var app = new ApartmentApp();
        int exit = int.MinValue;
        // This thread is a thread pool's, a multi-threaded apartment, as an app's main thread is.
        var starter = new Thread(() =>
        {
            try { exit = DesktopHost.Run(app, new DesktopOptions { Title = "apartment test", Width = 320, Height = 200, LiveStats = false }); }
            catch (InvalidOperationException) { exit = -1; } // no window to be had here
        });
        starter.SetApartmentState(ApartmentState.MTA);
        starter.Start();
        await Assert.That(starter.Join(TimeSpan.FromSeconds(60))).IsTrue();
        if (exit == -1) { Skip.Test("no window"); return; }
        await Assert.That(app.Starts).IsEqualTo(1);
        await Assert.That(app.Apartment).IsEqualTo(ApartmentState.STA);
        await Assert.That(exit).IsEqualTo(0);
    }
}
