using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace GpuCs.Platform.Sdl3;

/// <summary>
/// A window that draws its own frame on Windows (<see cref="WindowFrame.Custom"/>), still an ordinary overlapped
/// window to the system. SDL makes a borderless window a bare popup, which Windows gives no shadow, no rounded corners
/// (Windows 11), no snapping, no minimise and restore animations and no taskbar menu. So the window takes the usual
/// styles back (a caption, a sizing border, the system menu, minimise and maximise boxes), answers
/// <c>WM_NCCALCSIZE</c> with a client area that covers all of it, so nothing of the system's frame is drawn or
/// measured, and extends the DWM frame by a pixel, which is what makes DWM draw its own shadow and corners round it.
/// The edges resize from inside, through SDL's hit test, as a frame of the app's own does; a move begins as a press
/// on a real title bar does, so dragging to an edge snaps.
/// <para>Windows 11 shows its snap layouts while the pointer rests on a window's maximise button, which it finds by
/// asking <c>WM_NCHITTEST</c> and getting <c>HTMAXBUTTON</c>. The app says where its button is
/// (<see cref="SetMaximizeButton"/>) and the window answers so there. The pointer over it is then the system's, not
/// SDL's, so the window gives the app what it would have had: hover as pointer motion, and a press by taking the
/// mouse, which makes the window plain client again until the button is let go (and the layouts go away), and SDL
/// sees the motion and the release as it does any other.</para>
/// <para>Everything goes by the window handle, which SDL made. The procedure SDL installed is kept and called for
/// all else.</para>
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class WindowsFrame
{
    private const int GwlStyle = -16, GwlpWndProc = -4;
    private const uint UiaGetObject = 0x003D; // WM_GETOBJECT
    private const uint WsPopup = 0x80000000, WsCaption = 0x00C00000, WsSysMenu = 0x00080000, WsThickFrame = 0x00040000,
        WsMinimizeBox = 0x00020000, WsMaximizeBox = 0x00010000;
    private const uint WmNcDestroy = 0x0082, WmNcCalcSize = 0x0083, WmNcHitTest = 0x0084, WmNcMouseMove = 0x00A0,
        WmNcLButtonDown = 0x00A1, WmNcRButtonDown = 0x00A4, WmNcRButtonUp = 0x00A5, WmContextMenu = 0x007B,
        WmSize = 0x0005, WmSizing = 0x0214, WmEnterSizeMove = 0x0231, WmExitSizeMove = 0x0232, WmMouseMove = 0x0200, WmLButtonUp = 0x0202, WmCaptureChanged = 0x0215, WmNcMouseLeave = 0x02A2;
    private const nint HtClient = 1, HtCaption = 2, HtMaxButton = 9;
    private const int SwMaximize = 3, SwMinimize = 6, SwRestore = 9;
    private const uint SwpNoSize = 1, SwpNoMove = 2, SwpNoZOrder = 4, SwpNoActivate = 0x10, SwpFrameChanged = 0x20;
    private const uint MonitorDefaultToNearest = 2;
    private const uint DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private const uint TmeLeave = 2, TmeNonClient = 0x10, MouseEventMove = 1;

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Margins { public int Left, Right, Top, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public uint Size; public Rect Monitor, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct TrackMouse { public uint Size, Flags; public nint Window; public uint HoverTime; }

    // What is kept for each framed window.
    private sealed class State
    {
        public nint Previous;       // the procedure SDL installed, which handles everything we don't
        public Rect MaximizeButton; // client px, empty for none
        public bool Over;           // the pointer is on the button as a non-client area
        public bool Down;           // the button is held, the window plain client area until it is let go
        public bool Custom;         // the window draws its own frame (Apply): the rest of this procedure is for those
        public bool Sizing;         // Windows is in its loop for a drag of the window's edge or title bar
        public bool Pumping;        // the app is being run from inside it
    }

    private static readonly ConcurrentDictionary<nint, State> s_windows = new();

    /// <summary>
    /// Puts our procedure in front of SDL's, for messages SDL doesn't know: <c>WM_GETOBJECT</c> (UI Automation) for any window,
    /// and everything below for one that draws its own frame. Call once, before it is shown.
    /// </summary>
    public static void Attach(nint window)
    {
        if (s_windows.ContainsKey(window)) return;
        // Registered before the procedure is swapped in, which may be called at once.
        var state = new State();
        s_windows[window] = state;
        state.Previous = SetWindowLongPtrW(window, GwlpWndProc, (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&WindowProc);
    }

    /// <summary>Makes the window a framed one that draws its own frame. Call once, before it is shown.</summary>
    public static void Apply(nint window)
    {
        uint style = (uint)GetWindowLongPtrW(window, GwlStyle);
        style = (style & ~WsPopup) | WsCaption | WsSysMenu | WsThickFrame | WsMinimizeBox | WsMaximizeBox;
        Attach(window);
        s_windows[window].Custom = true;
        SetWindowLongPtrW(window, GwlStyle, (nint)style);
        // Has the frame measured again, through the procedure above.
        SetWindowPos(window, 0, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        // Windows 11 rounds the corners of a window it draws the frame of; earlier versions refuse and stay square.
        int round = DwmwcpRound;
        _ = DwmSetWindowAttribute(window, DwmwaWindowCornerPreference, &round, sizeof(int));
        // A frame of a pixel, for DWM to draw its shadow (and the 1 px border Windows 11 draws round its windows).
        var margins = new Margins { Bottom = 1 };
        _ = DwmExtendFrameIntoClientArea(window, &margins);
    }

    /// <summary>Where the app's maximise button is, in client px; an empty rectangle for none.</summary>
    public static void SetMaximizeButton(nint window, int x, int y, int width, int height)
    {
        if (s_windows.TryGetValue(window, out State? state))
            state.MaximizeButton = new Rect { Left = x, Top = y, Right = x + width, Bottom = y + height };
    }

    public static bool IsMaximized(nint window) => IsZoomed(window);

    /// <summary>Minimises, maximises or restores as the system menu's commands do, so Windows' animations run.</summary>
    public static void Minimize(nint window) => ShowWindow(window, SwMinimize);

    public static void ToggleMaximize(nint window) => ShowWindow(window, IsZoomed(window) ? SwRestore : SwMaximize);

    /// <summary>Starts a move as a press on a real title bar would, so that dragging to an edge or the top snaps.</summary>
    public static bool BeginMove(nint window)
    {
        Point at;
        if (!GetCursorPos(&at)) return false;
        // The app holds the mouse for the press; let go so the system can take it.
        ReleaseCapture();
        PostMessageW(window, WmNcLButtonDown, HtCaption, (nint)((at.Y << 16) | (at.X & 0xFFFF)));
        return true;
    }

    private static bool OverMaximizeButton(nint window, State state, nint lParam)
    {
        Rect b = state.MaximizeButton;
        if (b.Right <= b.Left || b.Bottom <= b.Top) return false;
        var at = new Point { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
        ScreenToClient(window, &at);
        // Not its first row, which is the top edge's to resize from.
        return at.X >= b.Left && at.X < b.Right && at.Y >= Math.Max(b.Top, 1) && at.Y < b.Bottom;
    }

    [UnmanagedCallersOnly]
    private static nint WindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        if (!s_windows.TryGetValue(window, out State? state) || state.Previous == 0) return DefWindowProcW(window, message, wParam, lParam);
        // A window with the system's frame: only what is asked of every window, the rest is SDL's and Windows'.
        if (!state.Custom && message != UiaGetObject && message != WmNcDestroy) return CallWindowProcW(state.Previous, window, message, wParam, lParam);
        switch (message)
        {
            case UiaGetObject:
                // A UI Automation client asking for this window's provider: the app's bridge answers for the windows it has.
                if (Sdl3Window.GetObject is { } getObject && getObject(window, wParam, lParam, out nint provider)) return provider;
                break;

            case WmNcCalcSize:
                // The client area is the whole window, with nothing of the system's frame. Maximised, a window with a
                // sizing border overhangs the screen by that border on every side: keep to the screen's work area.
                if (IsZoomed(window))
                {
                    var proposed = (Rect*)lParam; // the proposed window rectangle, first in either form of the message
                    var info = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
                    if (GetMonitorInfoW(MonitorFromRect(proposed, MonitorDefaultToNearest), &info))
                    {
                        proposed->Left = Math.Max(proposed->Left, info.Work.Left);
                        proposed->Top = Math.Max(proposed->Top, info.Work.Top);
                        proposed->Right = Math.Min(proposed->Right, info.Work.Right);
                        proposed->Bottom = Math.Min(proposed->Bottom, info.Work.Bottom);
                    }
                }
                return 0;

            case WmNcHitTest:
                // While the button is held the window is plain client area, so Windows stops showing the layouts.
                if (!state.Down && OverMaximizeButton(window, state, lParam)) return HtMaxButton;
                break;

            case WmNcMouseMove when wParam == HtMaxButton:
                if (!state.Over)
                {
                    state.Over = true;
                    var track = new TrackMouse { Size = (uint)sizeof(TrackMouse), Flags = TmeLeave | TmeNonClient, Window = window };
                    TrackMouseEvent(&track);
                }
                SendPointer(window, lParam);
                return 0;

            case WmNcMouseLeave:
                state.Over = false;
                SdlPointerLeft(window);
                return 0;

            case WmNcLButtonDown when wParam == HtMaxButton:
                // Take the mouse, so the release comes to us, and the window stops being the button, which puts the
                // layouts away as a click on a real one does. A nudge of the pointer makes Windows ask again. SDL
                // knows nothing of this press, so the app gets it from us: the press now, the motion and the release
                // as they come (below), which SDL is not shown, or it would take the motion for a press of its own.
                state.Down = true;
                SetCapture(window);
                SendPointer(window, lParam);
                SendButton(window, lParam, down: true, screen: true);
                mouse_event(MouseEventMove, 1, 0, 0, 0);
                mouse_event(MouseEventMove, -1, 0, 0, 0);
                return 0;

            case WmMouseMove when state.Down:
                Sdl3Window.PushPointerMove(window, (short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF));
                return 0;

            case WmLButtonUp when state.Down:
                state.Down = false;
                state.Over = false;
                ReleaseCapture();
                SendButton(window, lParam, down: false, screen: false);
                return 0;

            case WmCaptureChanged when state.Down: // the mouse was taken from us: the press is over
                state.Down = false;
                state.Over = false;
                SdlPointerLeft(window);
                break;

            case WmNcRButtonDown or WmNcRButtonUp or WmContextMenu when state.Over:
                return 0; // a right click on a caption button shows no window menu

            case WmEnterSizeMove:
                state.Sizing = true;
                break;

            case WmExitSizeMove:
                state.Sizing = false;
                break;

            case WmSizing when state.Sizing && !state.Pumping && !IsZoomed(window):
            {
                // lParam is the rectangle the window is about to be given. Windows resizes it as soon as this returns and,
                // until a frame of the new size arrives, shows the last one stretched to it, which looks like the whole
                // window slightly resizing: about 8 ms of every step, whatever the present mode. So the app lays out and
                // presents at the new size now, ahead of the window.
                var proposed = (Rect*)lParam;
                state.Pumping = true;
                try { Sdl3Window.PumpSizing(window, proposed->Right - proposed->Left, proposed->Bottom - proposed->Top); }
                finally { state.Pumping = false; }
                break;
            }

            case WmSize when state.Sizing && !state.Pumping:
            {
                // Windows runs its own loop while an edge is dragged, so the app's would not run until the button is let go
                // and the window would be resized only then. SDL has queued the new size by now: run the app on it.
                nint result = CallWindowProcW(state.Previous, window, message, wParam, lParam);
                state.Pumping = true;
                try { Sdl3Window.PumpModal(window); }
                finally { state.Pumping = false; }
                return result;
            }

            case WmNcDestroy:
                s_windows.TryRemove(window, out _);
                break;
        }
        return CallWindowProcW(state.Previous, window, message, wParam, lParam);
    }

    // The pointer is over the button, as the system's: SDL isn't told, so the app is, as a move of the pointer.
    private static void SendPointer(nint window, nint lParam)
    {
        var at = new Point { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
        ScreenToClient(window, &at);
        Sdl3Window.PushPointerMove(window, at.X, at.Y);
    }

    // A press or release of the left button at a point: the screen's (a non-client message) or the client's.
    private static void SendButton(nint window, nint lParam, bool down, bool screen)
    {
        var at = new Point { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
        if (screen) ScreenToClient(window, &at);
        Sdl3Window.PushPointerButton(window, at.X, at.Y, down);
    }

    private static void SdlPointerLeft(nint window) => Sdl3Window.PushPointerLeft(window);

    [LibraryImport("user32.dll")] private static partial nint GetWindowLongPtrW(nint window, int index);
    [LibraryImport("user32.dll")] private static partial nint SetWindowLongPtrW(nint window, int index, nint value);
    [LibraryImport("user32.dll")] private static partial nint CallWindowProcW(nint previous, nint window, uint message, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] private static partial nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint window, int command);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsZoomed(nint window);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(Point* point);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ScreenToClient(nint window, Point* point);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ReleaseCapture();
    [LibraryImport("user32.dll")] private static partial nint SetCapture(nint window);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TrackMouseEvent(TrackMouse* track);
    [LibraryImport("user32.dll")] private static partial void mouse_event(uint flags, int dx, int dy, uint data, nint extra);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromRect(Rect* rect, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfoW(nint monitor, MonitorInfo* info);
    [LibraryImport("dwmapi.dll")] private static partial int DwmSetWindowAttribute(nint window, uint attribute, void* value, uint size);
    [LibraryImport("dwmapi.dll")] private static partial int DwmExtendFrameIntoClientArea(nint window, Margins* margins);
}
