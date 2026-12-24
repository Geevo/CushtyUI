using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CushtyUI.Platform;

/// <summary>
/// A window that draws its own frame on Windows (<see cref="WindowFrame.Custom"/>), still an ordinary overlapped
/// window to the system. SDL makes a borderless window a bare popup, which Windows gives no shadow, no rounded corners
/// (Windows 11), no snapping, no minimise and restore animations and no taskbar menu. So the window takes the usual
/// styles back (a caption, a sizing border, the system menu, minimise and maximise boxes), answers
/// <c>WM_NCCALCSIZE</c> with a client area that covers all of it, so nothing of the system's frame is drawn or
/// measured, and extends the DWM frame by a pixel, which is what makes DWM draw its own shadow and corners round it.
/// A window that can be resized keeps the system's sizing border on its left, right and bottom, outside what is
/// drawn, as an ordinary window does: DWM leaves it unseen and the pointer turns to resize a few pixels off the
/// window's edge, not on its content. The top edge resizes from inside, through SDL's hit test, as a title bar's
/// does. A move begins as a press on a real title bar does, so dragging to an edge snaps.
/// <para>Windows 11 shows its snap layouts while the pointer rests on a window's maximise button, which it finds by
/// asking <c>WM_NCHITTEST</c> and getting <c>HTMAXBUTTON</c>. The app says where its button is
/// (<see cref="SetMaximizeButton"/>) and the window answers so there. The pointer over it is then the system's, not
/// SDL's, so the window gives the app what it would have had: hover as pointer motion, and a press by taking the
/// mouse, which makes the window plain client again until the button is let go (and the layouts go away), and SDL
/// sees the motion and the release as it does any other.</para>
/// <para>Everything goes by the window handle, which the window system made (SDL or the window of our own). The
/// procedure it installed is kept and called for all else, and what the app is told goes through its
/// <see cref="IWindowsFrameOwner"/>.</para>
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class WindowsFrame
{
    private const int GwlStyle = -16;
    private const int GwlpWndProc = -4;
    private const uint UiaGetObject = 0x003D; // WM_GETOBJECT

    // winuser.h, named in words: window styles (WS_), messages (WM_), hit-test results (HT) and show commands (SW_).
    private const uint StylePopup = 0x80000000;
    private const uint StyleCaption = 0x00C00000;
    private const uint StyleSystemMenu = 0x00080000;
    private const uint StyleThickFrame = 0x00040000;
    private const uint StyleMinimizeBox = 0x00020000;
    private const uint StyleMaximizeBox = 0x00010000;
    private const uint MessageNonClientDestroy = 0x0082;
    private const uint MessageGetMinMaxInfo = 0x0024;
    private const uint MessageGetDpiScaledSize = 0x02E4;
    private const uint MessageNonClientCalcSize = 0x0083;
    private const uint MessageNonClientHitTest = 0x0084;
    private const uint MessageNonClientMouseMove = 0x00A0;
    private const uint MessageNonClientLeftButtonDown = 0x00A1;
    private const uint MessageNonClientRightButtonDown = 0x00A4;
    private const uint MessageNonClientRightButtonUp = 0x00A5;
    private const uint MessageContextMenu = 0x007B;
    private const uint MessageSize = 0x0005;
    private const uint MessageSizing = 0x0214;
    private const uint MessageWindowPosChanged = 0x0047;
    private const uint MessageEnterSizeMove = 0x0231;
    private const uint MessageExitSizeMove = 0x0232;
    private const uint MessageMouseMove = 0x0200;
    private const uint MessageLeftButtonUp = 0x0202;
    private const uint MessageCaptureChanged = 0x0215;
    private const uint MessageNonClientMouseLeave = 0x02A2;
    private const nint HitNowhere = 0;
    private const nint HitClient = 1;
    private const nint HitCaption = 2;
    private const nint HitMaximizeButton = 9;
    private const int ShowMaximize = 3;
    private const int ShowMinimize = 6;
    private const int ShowRestore = 9;
    private const uint SwpNoSize = 1;
    private const uint SwpNoMove = 2;
    private const uint SwpNoZOrder = 4;
    private const uint SwpNoActivate = 0x10;
    private const uint SwpFrameChanged = 0x20;
    private const uint MonitorDefaultToNearest = 2;
    private const int MetricSizeFrameX = 32;
    private const int MetricSizeFrameY = 33;
    private const int MetricPaddedBorder = 92;
    private const uint DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private const uint TmeLeave = 2;
    private const uint TmeNonClient = 0x10;
    private const uint MouseEventMove = 1;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Size
    {
        public int Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left, Right, Top, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size; public Rect Monitor, Work; public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrackMouse
    {
        public uint Size, Flags; public nint Window; public uint HoverTime;
    }

    // What is kept for each framed window.
    private sealed class State
    {
        public nint Previous;       // the procedure installed before, which handles everything we don't
        public IWindowsFrameOwner? Owner; // the window the app knows, told what the system's frame keeps from it
        public Rect MaximizeButton; // client px, empty for none
        public bool Over;           // the pointer is on the button as a non-client area
        public bool Down;           // the button is held, the window plain client area until it is let go
        public bool Custom;         // the window draws its own frame (Apply): the rest of this procedure is for those
        public bool Edges;          // it keeps the system's sizing border left, right and below, outside what it draws
        public bool Sizing;         // Windows is in its loop for a drag of the window's edge or title bar
        public bool Pumping;        // the app is being run from inside it
        public Rect Proposed;       // the rectangle the drag's step gives the window (WM_SIZING), for MoveToSizing
    }

    private static readonly ConcurrentDictionary<nint, State> WindowStates = new();

    /// <summary>
    /// Puts our procedure in front of SDL's, for messages SDL doesn't know: <c>WM_GETOBJECT</c> (UI Automation) for any
    /// window,
    /// and everything below for one that draws its own frame. Call once, before it is shown.
    /// </summary>
    public static void Attach(nint window, IWindowsFrameOwner owner)
    {
        if (WindowStates.ContainsKey(window))
        {
            return;
        }

        // Registered before the procedure is swapped in, which may be called at once.
        var state = new State { Owner = owner };
        WindowStates[window] = state;
        var procedure = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&WindowProc;
        state.Previous = SetWindowLongPtrW(window, GwlpWndProc, procedure);
    }

    /// <summary>
    /// Makes the window a framed one that draws its own frame, with the system's sizing border round it when it can
    /// be resized. Call once, before it is shown: the window grows by that border, its client area kept as it was.
    /// </summary>
    public static void Apply(nint window, bool resizable, IWindowsFrameOwner owner)
    {
        uint style = (uint)GetWindowLongPtrW(window, GwlStyle);
        uint framed = StyleCaption | StyleSystemMenu | StyleThickFrame | StyleMinimizeBox | StyleMaximizeBox;
        style = (style & ~StylePopup) | framed;
        Attach(window, owner);
        WindowStates[window].Custom = true;
        WindowStates[window].Edges = resizable;
        GetClientRect(window, out Rect client);
        SetWindowLongPtrW(window, GwlStyle, (nint)style);
        // Has the frame measured again, through the procedure above.
        SetWindowPos(window, 0, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        if (resizable)
        {
            // The border now comes out of the window: it grows by it, where the app had it.
            GetWindowRect(window, out Rect outer);
            (int side, int bottom) = SizingBorder(GetDpiForWindow(window));
            SetWindowPos(window, 0, outer.Left - side, outer.Top, client.Right + (2 * side), client.Bottom + bottom,
                SwpNoZOrder | SwpNoActivate);
        }

        // Windows 11 rounds the corners of a window it draws the frame of; earlier versions refuse and stay square.
        int round = DwmwcpRound;
        _ = DwmSetWindowAttribute(window, DwmwaWindowCornerPreference, &round, sizeof(int));
        // A frame of a pixel, for DWM to draw its shadow (and the 1 px border Windows 11 draws round its windows).
        var margins = new Margins { Bottom = 1 };
        _ = DwmExtendFrameIntoClientArea(window, &margins);
    }

    /// <summary>
    /// Gives the window, now, the rectangle the step of a drag of its edge is about to give it (from inside
    /// <c>WM_SIZING</c>), so that the app can present its frame of that size just after: DWM takes up a move asked for
    /// after a present a composition after the present, and the frame was shown for a refresh in the window of the
    /// size before. Windows' own move, when the message returns, then finds the window there already.
    /// </summary>
    public static void MoveToSizing(nint window)
    {
        if (WindowStates.TryGetValue(window, out State? state) && state.Sizing)
        {
            Rect to = state.Proposed;
            int width = to.Right - to.Left, height = to.Bottom - to.Top;
            SetWindowPos(window, 0, to.Left, to.Top, width, height, SwpNoZOrder | SwpNoActivate);
        }
    }

    /// <summary>Where the app's maximise button is, in client px; an empty rectangle for none.</summary>
    public static void SetMaximizeButton(nint window, int x, int y, int width, int height)
    {
        if (WindowStates.TryGetValue(window, out State? state))
        {
            state.MaximizeButton = new Rect { Left = x, Top = y, Right = x + width, Bottom = y + height };
        }
    }

    public static bool IsMaximized(nint window) => IsZoomed(window);

    // The sizing border an ordinary window has at a DPI, on each side and below: unseen on Windows 10 and 11, but
    // where the pointer resizes it.
    /// <summary>
    /// The unseen sizing border a framed window of the app's own keeps left, right and below its client area, in
    /// physical px; none for a window that can't be resized or has no frame of the app's own.
    /// </summary>
    public static (int Side, int Bottom) Border(nint window)
    {
        bool edges = WindowStates.TryGetValue(window, out State? state) && state.Edges;
        return edges ? SizingBorder(GetDpiForWindow(window)) : (0, 0);
    }

    private static (int Side, int Bottom) SizingBorder(uint dpi)
    {
        int padded = GetSystemMetricsForDpi(MetricPaddedBorder, dpi);
        return (GetSystemMetricsForDpi(MetricSizeFrameX, dpi) + padded,
            GetSystemMetricsForDpi(MetricSizeFrameY, dpi) + padded);
    }

    // Whether a point on the screen is in the window's client area, not its sizing border.
    private static bool InClient(nint window, nint lParam)
    {
        var at = new Point { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
        ScreenToClient(window, &at);
        GetClientRect(window, out Rect client);
        return at.X >= 0 && at.X < client.Right && at.Y >= 0 && at.Y < client.Bottom;
    }

    /// <summary>
    /// Minimises, maximises or restores as the system menu's commands do, so Windows' animations run.
    /// </summary>
    public static void Minimize(nint window) => ShowWindow(window, ShowMinimize);

    public static void ToggleMaximize(nint window) => ShowWindow(window, IsZoomed(window) ? ShowRestore : ShowMaximize);

    /// <summary>
    /// Starts a move as a press on a real title bar would, so that dragging to an edge or the top snaps.
    /// </summary>
    public static bool BeginMove(nint window)
    {
        Point at;
        if (!GetCursorPos(&at))
        {
            return false;
        }

        // The app holds the mouse for the press; let go so the system can take it.
        ReleaseCapture();
        PostMessageW(window, MessageNonClientLeftButtonDown, HitCaption, (at.Y << 16) | (at.X & 0xFFFF));
        return true;
    }

    private static bool OverMaximizeButton(nint window, State state, nint lParam)
    {
        Rect button = state.MaximizeButton;
        if (button.Right <= button.Left || button.Bottom <= button.Top)
        {
            return false;
        }

        var at = new Point { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
        ScreenToClient(window, &at);
        // Not its first row, which is the top edge's to resize from.
        return at.X >= button.Left && at.X < button.Right && at.Y >= Math.Max(button.Top, 1) && at.Y < button.Bottom;
    }

    /// <summary>
    /// Whether a <c>WM_SIZING</c> is the drag of <paramref name="edge"/> (a <c>WMSZ_</c> value): it moves only the
    /// edges held. Holding an edge at the top of the screen, Windows also sends one with the rectangle a snap would
    /// give, the screen's whole height, and then the drag's own; a frame laid out for the first would be shown in a
    /// window of the second, the title bar above the screen and the bottom cut off.
    /// </summary>
    internal static bool IsDrag(int edge, Rect current, Rect proposed)
    {
        bool left = edge is SizeLeft or SizeTopLeft or SizeBottomLeft;
        bool right = edge is SizeRight or SizeTopRight or SizeBottomRight;
        bool top = edge is SizeTop or SizeTopLeft or SizeTopRight;
        bool bottom = edge is SizeBottom or SizeBottomLeft or SizeBottomRight;
        return (left || proposed.Left == current.Left)
            && (right || proposed.Right == current.Right)
            && (top || proposed.Top == current.Top)
            && (bottom || proposed.Bottom == current.Bottom);
    }

    private const int SizeLeft = 1;
    private const int SizeRight = 2;
    private const int SizeTop = 3;
    private const int SizeTopLeft = 4;
    private const int SizeTopRight = 5;
    private const int SizeBottom = 6;
    private const int SizeBottomLeft = 7;
    private const int SizeBottomRight = 8;

    [UnmanagedCallersOnly]
    private static nint WindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        if (!WindowStates.TryGetValue(window, out State? state) || state.Previous == 0)
        {
            return DefWindowProcW(window, message, wParam, lParam);
        }

        // A window with the system's frame: only what is asked of every window, the rest is SDL's and Windows'. That
        // includes running the app while Windows' loop for a drag of its edge runs, or it redraws only when let go.
        bool everyWindow = message is UiaGetObject or MessageNonClientDestroy or MessageEnterSizeMove
            or MessageExitSizeMove or MessageSizing or MessageSize;
        if (!state.Custom && !everyWindow)
        {
            return CallWindowProcW(state.Previous, window, message, wParam, lParam);
        }

        bool traced = message is MessageSizing or MessageWindowPosChanged;
        if (CushtyUI.Diagnostics.ResizeTrace.Enabled && state.Sizing && traced)
        {
            GetWindowRect(window, out Rect at);
            string what = message == MessageSizing ? "sizing" : "placed";
            CushtyUI.Diagnostics.ResizeTrace.Log("window", $"{what} {at.Left},{at.Top} to {at.Right},{at.Bottom}");
        }

        switch (message)
        {
            case UiaGetObject:
                // A UI Automation client asking for this window's provider: the app's bridge answers for the windows it
                // has.
                if (WindowHooks.GetObject is { } getObject && getObject(window, wParam, lParam, out nint provider))
                {
                    return provider;
                }

                break;

            case MessageNonClientCalcSize:
                ClientArea(window, state, (Rect*)lParam);
                return 0;

            case MessageNonClientHitTest:
                if (TryHitTest(window, state, wParam, lParam, out nint hit))
                {
                    return hit;
                }

                break;

            case MessageGetMinMaxInfo when state.Edges:
                {
                    // SDL gives its sizes as the window's, which has the sizing border round its client area too.
                    nint result = CallWindowProcW(state.Previous, window, message, wParam, lParam);
                    var info = (MinMaxInfo*)lParam;
                    (int side, int bottom) = SizingBorder(GetDpiForWindow(window));
                    info->MinTrackSize.X += 2 * side;
                    info->MinTrackSize.Y += bottom;
                    info->MaxTrackSize.X += 2 * side;
                    info->MaxTrackSize.Y += bottom;
                    return result;
                }

            case MessageGetDpiScaledSize when state.Edges:
                ScaledSize(GetDpiForWindow(window), (uint)wParam, (Size*)lParam);
                return 1;

            case MessageNonClientMouseMove when wParam == HitMaximizeButton:
                OverMaximize(window, state, lParam);
                return 0;

            case MessageNonClientMouseLeave:
                state.Over = false;
                state.Owner?.PointerLeft();
                return 0;

            case MessageNonClientLeftButtonDown when wParam == HitMaximizeButton:
                PressMaximize(window, state, lParam);
                return 0;

            case MessageMouseMove when state.Down:
                state.Owner?.PointerMove((short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF));
                return 0;

            case MessageLeftButtonUp when state.Down:
                state.Down = false;
                state.Over = false;
                ReleaseCapture();
                SendButton(window, state, lParam, down: false, screen: false);
                return 0;

            case MessageCaptureChanged when state.Down: // the mouse was taken from us: the press is over
                state.Down = false;
                state.Over = false;
                state.Owner?.PointerLeft();
                break;

            case MessageNonClientRightButtonDown or MessageNonClientRightButtonUp or MessageContextMenu when state.Over:
                return 0; // a right click on a caption button shows no window menu

            case MessageEnterSizeMove:
                state.Sizing = true;
                break;

            case MessageExitSizeMove:
                state.Sizing = false;
                break;

            case MessageSizing when state.Sizing && !state.Pumping && !IsZoomed(window):
                PresentAhead(window, state, (int)wParam, (Rect*)lParam);
                break;

            case MessageSize when state.Sizing && !state.Pumping:
                {
                    // Windows runs its own loop while an edge is dragged, so the app's would not run until the button
                    // is let go and the window would be resized only then. SDL has queued the new size by now: run the
                    // app on it.
                    nint result = CallWindowProcW(state.Previous, window, message, wParam, lParam);
                    state.Pumping = true;
                    try
                    {
                        state.Owner?.PumpModal();
                    }
                    finally
                    {
                        state.Pumping = false;
                    }

                    return result;
                }

            case MessageNonClientDestroy:
                WindowStates.TryRemove(window, out _);
                break;
        }

        return CallWindowProcW(state.Previous, window, message, wParam, lParam);
    }

    // The client area is the whole window but the sizing border left, right and below, with nothing of the system's
    // caption. Maximised, a window with a sizing border overhangs the screen by that border on every side: keep to the
    // screen's work area. The proposed window rectangle comes first in either form of the message.
    private static void ClientArea(nint window, State state, Rect* proposed)
    {
        if (!IsZoomed(window))
        {
            // Full screen takes the frame off (no sizing border in the style): the client area is all of it.
            bool sizingBorder = ((uint)GetWindowLongPtrW(window, GwlStyle) & StyleThickFrame) != 0;
            if (state.Edges && sizingBorder)
            {
                (int side, int bottom) = SizingBorder(GetDpiForWindow(window));
                proposed->Left += side;
                proposed->Right -= side;
                proposed->Bottom -= bottom;
            }

            return;
        }

        var info = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
        if (GetMonitorInfoW(MonitorFromRect(proposed, MonitorDefaultToNearest), &info))
        {
            proposed->Left = Math.Max(proposed->Left, info.Work.Left);
            proposed->Top = Math.Max(proposed->Top, info.Work.Top);
            proposed->Right = Math.Min(proposed->Right, info.Work.Right);
            proposed->Bottom = Math.Min(proposed->Bottom, info.Work.Bottom);
        }
    }

    // What the pointer is over where it isn't SDL's to say: the maximise button, as the system's is, or the sizing
    // border.
    private static bool TryHitTest(nint window, State state, nint wParam, nint lParam, out nint hit)
    {
        // While the button is held the window is plain client area, so Windows stops showing the layouts.
        if (!state.Down && OverMaximizeButton(window, state, lParam))
        {
            hit = HitMaximizeButton;
            return true;
        }

        // The sizing border is the system's: which edge or corner it is, as for any window. SDL's hit test knows only
        // the client area and would take the border for it.
        if (state.Edges && !IsZoomed(window) && !InClient(window, lParam))
        {
            nint edge = DefWindowProcW(window, MessageNonClientHitTest, wParam, lParam);
            hit = edge == HitClient ? HitNowhere : edge;
            return true;
        }

        hit = 0;
        return false;
    }

    // Moved to a screen of another scale: the client area scales and the border is the new screen's, where SDL would
    // scale the border with it and the client area would come out short.
    private static void ScaledSize(uint from, uint to, Size* size)
    {
        (int fromSide, int fromBottom) = SizingBorder(from);
        (int toSide, int toBottom) = SizingBorder(to);
        int clientWidth = (int)MathF.Round((size->Width - (2 * fromSide)) * (float)to / from);
        int clientHeight = (int)MathF.Round((size->Height - fromBottom) * (float)to / from);
        size->Width = clientWidth + (2 * toSide);
        size->Height = clientHeight + toBottom;
    }

    // The pointer over the maximise button: told when it leaves, and the app told where it is.
    private static void OverMaximize(nint window, State state, nint lParam)
    {
        if (!state.Over)
        {
            state.Over = true;
            var track = new TrackMouse
            {
                Size = (uint)sizeof(TrackMouse),
                Flags = TmeLeave | TmeNonClient,
                Window = window,
            };
            TrackMouseEvent(&track);
        }

        SendPointer(window, state, lParam);
    }

    // Take the mouse, so the release comes to us, and the window stops being the button, which puts the layouts away
    // as a click on a real one does. A nudge of the pointer makes Windows ask again. SDL knows nothing of this press,
    // so the app gets it from us: the press now, the motion and the release as they come, which SDL is not shown, or
    // it would take the motion for a press of its own.
    private static void PressMaximize(nint window, State state, nint lParam)
    {
        state.Down = true;
        SetCapture(window);
        SendPointer(window, state, lParam);
        SendButton(window, state, lParam, down: true, screen: true);
        mouse_event(MouseEventMove, 1, 0, 0, 0);
        mouse_event(MouseEventMove, -1, 0, 0, 0);
    }

    // The window is about to be given the proposed rectangle. Windows resizes it as soon as this returns and, until a
    // frame of the new size arrives, shows the last one stretched to it, which looks like the whole window slightly
    // resizing: about 8 ms of every step, whatever the present mode. So the app lays out and presents at the new size
    // now, ahead of the window.
    private static void PresentAhead(nint window, State state, int edge, Rect* proposed)
    {
        GetWindowRect(window, out Rect current);
        if (!IsDrag(edge, current, *proposed))
        {
            return; // Windows asking where a snap would put the window, which it isn't given
        }

        state.Pumping = true;
        try
        {
            state.Proposed = *proposed;
            // The client area is what the app lays out: the window's own, less the system's frame round it.
            GetClientRect(window, out Rect client);
            int frameWidth = current.Right - current.Left - client.Right;
            int frameHeight = current.Bottom - current.Top - client.Bottom;
            int proposedWidth = proposed->Right - proposed->Left - frameWidth;
            int proposedHeight = proposed->Bottom - proposed->Top - frameHeight;
            state.Owner?.PumpSizing(proposedWidth, proposedHeight);
        }
        finally
        {
            state.Pumping = false;
        }
    }

    // The pointer is over the button, as the system's: SDL isn't told, so the app is, as a move of the pointer.
    private static void SendPointer(nint window, State state, nint lParam)
    {
        var at = new Point { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
        ScreenToClient(window, &at);
        state.Owner?.PointerMove(at.X, at.Y);
    }

    // A press or release of the left button at a point: the screen's (a non-client message) or the client's.
    private static void SendButton(nint window, State state, nint lParam, bool down, bool screen)
    {
        var at = new Point { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
        if (screen)
        {
            ScreenToClient(window, &at);
        }

        state.Owner?.PointerButton(at.X, at.Y, down);
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetWindowLongPtrW(nint window, int index);

    [LibraryImport("user32.dll")]
    private static partial nint SetWindowLongPtrW(nint window, int index, nint value);

    [LibraryImport("user32.dll")]
    private static partial nint CallWindowProcW(nint previous, nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint window, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsZoomed(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out Rect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint window, out Rect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(Point* point);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ScreenToClient(nint window, Point* point);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReleaseCapture();

    [LibraryImport("user32.dll")]
    private static partial nint SetCapture(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TrackMouseEvent(TrackMouse* track);

    [LibraryImport("user32.dll")]
    private static partial void mouse_event(uint flags, int dx, int dy, uint data, nint extra);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromRect(Rect* rect, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, MonitorInfo* info);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint window);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int index, uint dpi);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, uint attribute, void* value, uint size);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmExtendFrameIntoClientArea(nint window, Margins* margins);
}
