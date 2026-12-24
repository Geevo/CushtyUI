using System.Runtime.InteropServices;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Platform.Sdl3;

namespace CushtyUI.Tests;

// A window that draws its own frame on Windows (WindowFrame.Custom) is an ordinary overlapped window to the system,
// with the whole of it the app's: Windows then draws the shadow and rounds the corners, snaps it and animates it. These
// make a real window and ask Windows.
[NotInParallel("windows")]
public partial class WindowsFrameTests
{
    private const int GwlStyle = -16, NonClientHitTestMessage = 0x84;
    private const uint StylePopup = 0x80000000, StyleCaption = 0x00C00000, StyleThickFrame = 0x00040000;
    private const uint StyleMinimizeBox = 0x00020000, StyleMaximizeBox = 0x00010000;
    private const nint HitClient = 1, HitMaxButton = 9;
    private const nint HitLeft = 10, HitRight = 11, HitTop = 12, HitBottom = 15, HitBottomLeft = 16;

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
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

    private static Sdl3Window Open(bool resizable = true)
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Windows only");
        }

        CushtyUI.Tests.Ports.Oracle.RequireSdl();
        try
        {
            return new Sdl3Window("frame test", 640, 400, resizable, WindowFrame.Custom);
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
    [Arguments(true)]
    [Arguments(false)]
    public async Task ItIsAnOverlappedWindowWhoseClientAreaIsAllOfItButTheSizingBorder(bool resizable)
    {
        using Sdl3Window window = Open(resizable);
        nint hwnd = window.GetNativeSurface().Window;
        uint style = (uint)GetWindowLongPtr(hwnd, GwlStyle);
        // The styles that make Windows draw a shadow and corners, snap, animate and show the taskbar's menu.
        await Assert.That(style & StylePopup).IsEqualTo(0u);
        const uint Framed = StyleCaption | StyleThickFrame | StyleMinimizeBox | StyleMaximizeBox;
        await Assert.That(style & Framed).IsEqualTo(Framed);
        // Nothing of the system's caption is measured; the sizing border left, right and below is, outside the
        // client area, when the window can be resized. The app's size is the client area's either way.
        (int width, int height) = ClientSize(hwnd);
        (int outerWidth, int outerHeight) = OuterSize(hwnd);
        await Assert.That(window.PixelSize).IsEqualTo((width, height));
        await Assert.That(outerHeight - height).IsEqualTo(resizable ? (outerWidth - width) / 2 : 0);
        await Assert.That(outerWidth - width).IsEqualTo(resizable ? (outerHeight - height) * 2 : 0);
        if (resizable)
        {
            await Assert.That(outerWidth - width).IsGreaterThan(0);
        }

        await Assert.That(window.Inset).IsEqualTo(0); // no margin of ours: DWM draws the shadow outside the window
    }

    // A native window resizes from a few pixels outside its edge, where the system's sizing border is, unseen; ours
    // resized only from inside, over its content, a pointer just off the edge going to the window under it.
    [Test]
    public async Task ThePointerJustOffTheLeftRightAndBottomEdgesResizesAsOnANativeWindow()
    {
        using Sdl3Window window = Open();
        nint hwnd = window.GetNativeSurface().Window;
        (int width, int height) = ClientSize(hwnd);
        int middleX = width / 2, middleY = height / 2;
        await Assert.That(HitTest(hwnd, -3, middleY)).IsEqualTo(HitLeft);
        await Assert.That(HitTest(hwnd, width + 2, middleY)).IsEqualTo(HitRight);
        await Assert.That(HitTest(hwnd, middleX, height + 2)).IsEqualTo(HitBottom);
        await Assert.That(HitTest(hwnd, -3, height + 2)).IsEqualTo(HitBottomLeft);
        // Inside those edges is the app's content, as a native window's is; the top, with no border above it,
        // resizes from inside, as a title bar's does.
        await Assert.That(HitTest(hwnd, 2, middleY)).IsEqualTo(HitClient);
        await Assert.That(HitTest(hwnd, width - 3, middleY)).IsEqualTo(HitClient);
        await Assert.That(HitTest(hwnd, middleX, height - 3)).IsEqualTo(HitClient);
        await Assert.That(HitTest(hwnd, middleX, 2)).IsEqualTo(HitTop);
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

    // Holding the top edge at the top of the screen, Windows sends a WM_SIZING with where a snap would put the window
    // (the work area's whole height) before the drag's own (measured: 0-1392, then -5-1199, the window at -5-1199). A
    // frame laid out for the first was shown in a window of the second: the title bar above the screen, the bottom cut.
    [Test]
    public async Task ASizingThatMovesAnEdgeNotHeldIsASnapAndNotTheDrag()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Windows only");
            return;
        }

        const int Top = 3, BottomRight = 8;
        var window = new WindowsFrame.Rect { Left = 753, Top = -5, Right = 2116, Bottom = 1199 };
        WindowsFrame.Rect drag = window with { Top = -13 };
        WindowsFrame.Rect snap = window with { Top = 0, Bottom = 1392 };
        WindowsFrame.Rect corner = window with { Right = 2200, Bottom = 1250 };

        await Assert.That(WindowsFrame.IsDrag(Top, window, drag)).IsTrue();
        await Assert.That(WindowsFrame.IsDrag(Top, window, snap)).IsFalse();
        await Assert.That(WindowsFrame.IsDrag(BottomRight, window, corner)).IsTrue();
        await Assert.That(WindowsFrame.IsDrag(BottomRight, window, snap)).IsFalse();
    }

    // A window with the system's frame was resized only when its edge was let go: Windows runs a loop of its own while
    // an edge is dragged, and every message of such a window went straight to SDL, which doesn't render in that loop.
    // Now its sizing runs the app at each step, as a frame of the app's own does, at the client size the drag proposes.
    [Test]
    public async Task AWindowWithTheSystemsFrameIsLaidOutAsItsEdgeIsDragged()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Windows only");
            return;
        }

        const uint EnterSizeMove = 0x0231, ExitSizeMove = 0x0232, Sizing = 0x0214;
        const int Right = 2;
        Sdl3Window sdl;
        CushtyUI.Tests.Ports.Oracle.RequireSdl();
        try
        {
            sdl = new Sdl3Window("frame test", 640, 400, resizable: true, WindowFrame.System);
        }
        catch (InvalidOperationException exception)
        {
            Skip.Test("no window: " + exception.Message);
            return;
        }

        using (sdl)
        {
            nint window = sdl.NativeHandle;
            GetWindowRect(window, out Rect outer);
            GetClientRect(window, out Rect client);
            var sizes = new List<(int Width, int Height)>();
            Action<uint, int, int>? was = Sdl3Window.ModalSizing;
            Sdl3Window.ModalSizing = (_, width, height) => sizes.Add((width, height));
            try
            {
                SendMessage(window, EnterSizeMove, 0, 0);
                SendSizing(window, Sizing, Right, outer with { Right = outer.Right + 100 });
                SendMessage(window, ExitSizeMove, 0, 0);
            }
            finally
            {
                Sdl3Window.ModalSizing = was;
            }

            await Assert.That(sizes.Count).IsEqualTo(1);
            await Assert.That(sizes[0]).IsEqualTo((client.Right + 100, client.Bottom));
        }
    }

    // Dragging the top edge, each step's frame was shown for a refresh in the window of the size before, the page
    // jumping by the step and back: DWM takes up a move asked for after a present a composition later. So the host,
    // with its frame of the step's size drawn, moves the window itself from inside the step, then presents.
    [Test]
    [Arguments(WindowFrame.Custom)]
    [Arguments(WindowFrame.System)]
    public async Task AStepOfADragMovesTheWindowWhenTheHostAsksAndNotOnlyAfterIt(WindowFrame frame)
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Windows only");
            return;
        }

        const uint EnterSizeMove = 0x0231, ExitSizeMove = 0x0232, Sizing = 0x0214;
        const int Top = 3;
        Sdl3Window sdl;
        CushtyUI.Tests.Ports.Oracle.RequireSdl();
        try
        {
            sdl = new Sdl3Window("frame test", 640, 400, resizable: true, frame);
        }
        catch (InvalidOperationException exception)
        {
            Skip.Test("no window: " + exception.Message);
            return;
        }

        using (sdl)
        {
            nint window = sdl.NativeHandle;
            GetWindowRect(window, out Rect outer);
            Rect step = outer with { Top = outer.Top - 40 };
            Rect during = default;
            Action<uint, int, int>? was = Sdl3Window.ModalSizing;
            Sdl3Window.ModalSizing = (id, _, _) =>
            {
                Sdl3Window.MoveToSizing(id);
                GetWindowRect(window, out during);
            };
            try
            {
                SendMessage(window, EnterSizeMove, 0, 0);
                SendSizing(window, Sizing, Top, step);
                SendMessage(window, ExitSizeMove, 0, 0);
            }
            finally
            {
                Sdl3Window.ModalSizing = was;
            }

            await Assert.That(during).IsEqualTo(step);
        }
    }

    private static unsafe void SendSizing(nint window, uint message, int edge, Rect proposed) =>
        SendMessage(window, message, edge, (nint)(&proposed));
}
