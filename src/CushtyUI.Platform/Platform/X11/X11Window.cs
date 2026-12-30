using System.Diagnostics;
using CushtyUI.Diagnostics;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.X11;

/// <summary>
/// A window on X11, made with libxcb directly: a top-level window the renderer draws into through Vulkan's xcb
/// surface. Sizes are the server's physical pixels; the app's logical pixels are them over the scale Xft.dpi gives.
/// A frame of the app's own (<see cref="WindowFrame.Custom"/>) asks the window manager for no decorations (Motif
/// hints) and, where a compositor runs and the screen has a visual with alpha, has a transparent margin round it for
/// its shadow, told to the window manager as _GTK_FRAME_EXTENTS so it places and snaps the window inside it.
/// Without a compositor it has neither margin nor rounded corners. The system's frame is the window manager's.
/// </summary>
internal sealed unsafe class X11Window : IPlatformWindow
{
    private LinuxWebViews? _webViews;

    /// <inheritdoc/>
    IWebViewHost? IWindowControls.WebViews => _webViews ??= new LinuxWebViews(this);

    private static uint s_nextId = 1;
    private static readonly FrameStyle Style = FrameStyle.Current;

    /// <summary>The app's identifier for the desktop (WM_CLASS), set before the first window.</summary>
    public static string? AppId { get; set; }

    private readonly uint _colormap;
    private readonly bool _ownShadow, _resizable;
    private int _width, _height; // the X window, margin included, physical px
    private float _margin; // the shadow's margin round the window, logical px; 0 while maximized or full screen
    private float _scale;
    private bool _maximized, _fullscreen, _hidden, _above, _modal, _closed, _mapped;
    private int _minWidth, _minHeight; // logical px, 0 for none
    private int _maxWidth, _maxHeight; // logical px, 0 for none
    private bool _minimizeButton = true, _maximizeButton = true;
    private WindowBounds _restored; // logical size, physical position: where it goes back to
    private int _x, _y;
    private bool _positionKnown, _positionGiven;
    private uint _display;
    private int _wakes; // WakePresentation | WakePlain, set from any thread
    private const int WakePresentation = 1, WakePlainBit = 2;
    private int _lastWidth = -1, _lastHeight = -1, _lastInset = -1;
    private float _lastScale = -1;

    /// <summary>The X window.</summary>
    internal uint Handle { get; }

    public uint Id { get; }

    public string VideoDriver => "x11";

    public WindowFrame Frame { get; }

    public bool IsShown { get; private set; }

    public bool DrawsOnlyOnceShown => false;

    /// <summary>The file dialogs over this window (the desktop portal's, set by the host).</summary>
    public IFileDialogHost FileDialogs { get; set; } = NoFileDialogs.Instance;

    public WindowCapabilities Capabilities
    {
        get
        {
            WindowCapabilities capabilities = WindowCapabilities.All;
            if (!X11Connection.Supports(X11Atoms.GtkShowWindowMenu))
            {
                capabilities &= ~WindowCapabilities.WindowMenu;
            }

            if (!X11Connection.Supports(X11Atoms.NetWmMoveResize))
            {
                capabilities &= ~WindowCapabilities.Resize;
            }

            return capabilities;
        }
    }

    /// <summary>
    /// Whether a window has a margin for the app's shadow: its own frame, and both a visual with alpha and a
    /// compositor to blend it. Without them the window has no margin, and so square corners.
    /// </summary>
    public static bool HasShadowMargin(WindowFrame frame, bool alphaVisual, bool compositing) =>
        frame == WindowFrame.Custom && alphaVisual && compositing;

    /// <summary>
    /// Opens a window, hidden until <see cref="Show"/>: where it was asked to be, else centred on the monitor the
    /// pointer is on, or where the window manager puts it with <paramref name="systemPlaces"/>.
    /// </summary>
    public X11Window(
        string title, WindowBounds placement, bool resizable, WindowFrame frame, bool maximized,
        bool systemPlaces = false)
    {
        if (!X11Connection.Connect())
        {
            throw new InvalidOperationException("No X server answered (DISPLAY).");
        }

        nint connection = X11Connection.Connection;
        Id = s_nextId++;
        Frame = frame;
        _resizable = resizable;
        _scale = X11Connection.Scale;
        _ownShadow = HasShadowMargin(frame, X11Connection.ArgbVisual != 0, X11Connection.Compositing);
        _margin = _ownShadow && !maximized ? Style.Margin : 0;
        // The content and the margin rounded apart, so the content is the size asked for.
        _width = Physical(Math.Max(1, placement.Width)) + (2 * Inset);
        _height = Physical(Math.Max(1, placement.Height)) + (2 * Inset);
        if (placement.X is int x && placement.Y is int y)
        {
            // Screen coordinates, as Bounds gives them back: the window's own top-left, inside its margin.
            (_x, _y, _positionKnown, _positionGiven) = (x - Inset, y - Inset, true, true);
        }
        else if (!systemPlaces && X11Connection.PointerOnScreen() is (int pointerX, int pointerY))
        {
            // Centred on the pointer's monitor, in the part the panels leave: where the user is looking.
            X11Connection.MonitorArea monitor = X11Connection.MonitorBoundsAt(pointerX, pointerY);
            if (monitor.WorkWidth > 0)
            {
                _x = monitor.WorkX + ((monitor.WorkWidth - _width) / 2);
                _y = monitor.WorkY + ((monitor.WorkHeight - _height) / 2);
                (_positionKnown, _positionGiven) = (true, true);
            }
        }

        Handle = Xcb.xcb_generate_id(connection);
        const uint BackPixmap = 0x1, BorderPixel = 0x8, ColormapAttribute = 0x2000;
        const uint Events = 0x1 | 0x2 | 0x4 | 0x8 | 0x10 | 0x20 | 0x40 | 0x8000 | 0x20000 | 0x200000
            | X11Connection.PropertyChangeMask; // keys, buttons, crossing, motion, expose, structure, focus, property
        const ushort InputOutput = 1;
        uint* values = stackalloc uint[4];
        uint mask;
        byte depth;
        uint visual;
        if (_ownShadow)
        {
            // A visual unlike the root's needs its own colormap and border.
            _colormap = Xcb.xcb_generate_id(connection);
            Xcb.xcb_create_colormap(connection, 0, _colormap, X11Connection.Root, X11Connection.ArgbVisual);
            (values[0], values[1], values[2], values[3]) = (0, 0, Events, _colormap);
            mask = BackPixmap | BorderPixel | X11Connection.EventMaskAttribute | ColormapAttribute;
            (depth, visual) = (32, X11Connection.ArgbVisual);
        }
        else
        {
            (values[0], values[1]) = (0, Events);
            mask = BackPixmap | X11Connection.EventMaskAttribute;
            (depth, visual) = (0, 0); // the root's
        }

        Xcb.xcb_create_window(
            connection, depth, Handle, X11Connection.Root, (short)_x, (short)_y, (ushort)_width, (ushort)_height, 0,
            InputOutput, visual, mask, values);
        X11Connection.SelectXInput(Handle);
        X11Connection.AddWindow(this);
        SetIdentity();
        SetTitle(title);
        SetMotifHints();

        X11Connection.SetProperty(Handle, X11Atoms.NetWmWindowType, X11Atoms.Atom, [X11Atoms.NetWmWindowTypeNormal]);
        if (!resizable)
        {
            (_minWidth, _minHeight) = (placement.Width, placement.Height);
        }

        _maximized = maximized;
        SetSizeHints();
        SetFrameExtents();
        _restored = new WindowBounds(null, null, placement.Width, placement.Height);
    }

    /// <summary>
    /// _MOTIF_WM_HINTS (flags, functions, decorations, input mode, status): no decorations for a frame of the app's
    /// own or none, and without the functions of a caption button the window leaves out.
    /// </summary>
    public static uint[] MotifHints(bool systemFrame, bool minimize, bool maximize)
    {
        const uint FunctionsGiven = 1, DecorationsGiven = 2;
        const uint Resize = 2, Move = 4, Minimize = 8, Maximize = 16, Close = 32;
        uint flags = systemFrame ? 0 : DecorationsGiven;
        uint functions = 0;
        if (!minimize || !maximize)
        {
            flags |= FunctionsGiven;
            functions = Resize | Move | Close | (minimize ? Minimize : 0) | (maximize ? Maximize : 0);
        }

        return [flags, functions, 0, 0, 0];
    }

    private void SetMotifHints()
    {
        uint[] hints = MotifHints(Frame == WindowFrame.System, _minimizeButton, _maximizeButton && _resizable);
        if (hints[0] != 0)
        {
            X11Connection.SetProperty(Handle, X11Atoms.MotifWmHints, X11Atoms.MotifWmHints, hints);
        }
    }

    private int Physical(float logical) => (int)MathF.Round(logical * _scale);

    // WM_PROTOCOLS, the process and machine (so the window manager can tell the app hangs), and WM_CLASS.
    private void SetIdentity()
    {
        uint[] protocols = [X11Atoms.WmDeleteWindow, X11Atoms.NetWmPing];
        X11Connection.SetProperty(Handle, X11Atoms.WmProtocols, X11Atoms.Atom, protocols);
        X11Connection.SetProperty(Handle, X11Atoms.NetWmPid, X11Atoms.Cardinal, [(uint)Environment.ProcessId]);
        X11Connection.SetText(Handle, X11Atoms.WmClientMachine, X11Atoms.String, Environment.MachineName);
        string appId = AppId is { Length: > 0 } id ? id : Process.GetCurrentProcess().ProcessName;
        X11Connection.SetText(Handle, X11Atoms.WmClass, X11Atoms.String, appId + "\0" + appId + "\0");
    }

    /// <summary>
    /// WM_NORMAL_HINTS (ICCCM's XSizeHints as 18 cardinals): the position, where the app gave one, and the least and
    /// most size, physical px with the shadow's margin, where the window has them (a fixed size is both).
    /// </summary>
    public static uint[] SizeHints(bool positionGiven, int minWidth, int minHeight, int maxWidth, int maxHeight)
    {
        const uint UserPosition = 1, ProgramPosition = 4, MinSize = 16, MaxSize = 32;
        const uint WindowGravity = 512, StaticGravity = 10;
        const int FlagsAt = 0, MinAt = 5, MaxAt = 7, GravityAt = 17;
        uint[] hints = new uint[18];

        // The position asked for is the window's own, as the one read back is. Without this a window manager puts its
        // title bar there, and a window given its own position again moves down by one each time.
        hints[GravityAt] = StaticGravity;
        uint flags = WindowGravity | (positionGiven ? UserPosition | ProgramPosition : 0);
        if (minWidth > 0 && minHeight > 0)
        {
            flags |= MinSize;
            (hints[MinAt], hints[MinAt + 1]) = ((uint)minWidth, (uint)minHeight);
        }

        if (maxWidth > 0 && maxHeight > 0)
        {
            flags |= MaxSize;
            (hints[MaxAt], hints[MaxAt + 1]) = ((uint)maxWidth, (uint)maxHeight);
        }

        hints[FlagsAt] = flags;
        return hints;
    }

    private void SetSizeHints()
    {
        int extra = 2 * Inset;
        int least = _minWidth > 0 ? Physical(_minWidth) + extra : 0;
        int leastHeight = _minHeight > 0 ? Physical(_minHeight) + extra : 0;
        int most = _maxWidth > 0 ? Physical(_maxWidth) + extra : 0;
        int mostHeight = _maxHeight > 0 ? Physical(_maxHeight) + extra : 0;
        if (_maxWidth > 0 != _maxHeight > 0)
        {
            // XSizeHints bounds both sides or neither: the other as large as a window can be.
            const int Unbounded = short.MaxValue;
            (most, mostHeight) = (most > 0 ? most : Unbounded, mostHeight > 0 ? mostHeight : Unbounded);
        }

        if (!_resizable)
        {
            (most, mostHeight) = (least, leastHeight);
        }

        uint[] hints = SizeHints(_positionGiven, least, leastHeight, most, mostHeight);
        X11Connection.SetProperty(Handle, X11Atoms.WmNormalHints, X11Atoms.WmSizeHints, hints);
    }

    // The shadow's margin, told to the window manager (it places, maximizes and snaps the window inside it), and the
    // input region: the window and a little past it, where a press takes the edge, so the rest of the shadow lets
    // presses through to what's under it.
    private void SetFrameExtents()
    {
        int inset = Inset;
        if (!_ownShadow)
        {
            return;
        }

        uint side = (uint)inset;
        X11Connection.SetProperty(Handle, X11Atoms.GtkFrameExtents, X11Atoms.Cardinal, [side, side, side, side]);
        if (Xcb.ShapeRectangles == null)
        {
            return;
        }

        int reach = inset == 0 ? 0 : Math.Min(inset, Physical(Style.ResizeOutside));
        var region = new Rectangle
        {
            X = (short)(inset - reach),
            Y = (short)(inset - reach),
            Width = (ushort)Math.Max(1, _width - (2 * (inset - reach))),
            Height = (ushort)Math.Max(1, _height - (2 * (inset - reach))),
        };
        const byte Set = 0, InputKind = 2, Unsorted = 0;
        Xcb.ShapeRectangles(X11Connection.Connection, Set, InputKind, Unsorted, Handle, 0, 0, 1, &region);
    }

    // Main thread ---------------------------------------------------------------------------------------------------

    internal void OnEvent(int type, byte* xEvent)
    {
        switch (type)
        {
            case X11Connection.Expose when Xcb.U16(xEvent, 16) == 0: // the last of a run
                if (IsShown)
                {
                    QueueSizeChange(force: false);
                }

                break;
            case X11Connection.MapNotify:
                _mapped = true;
                break;
            case X11Connection.ConfigureNotify:
                OnConfigure(xEvent);
                break;
            case X11Connection.PropertyNotify when Xcb.U32(xEvent, 8) == X11Atoms.NetWmState:
                ReadState();
                break;
            case X11Connection.ClientMessage when Xcb.U32(xEvent, 8) == X11Atoms.WmProtocols:
                OnProtocol(xEvent);
                break;
            default:
                break;
        }
    }

    private void OnConfigure(byte* xEvent)
    {
        const int XField = 16, YField = 18, WidthField = 20, HeightField = 22;
        bool sentByWindowManager = (xEvent[0] & 0x80) != 0;
        bool movedOnScreen = false;
        if (sentByWindowManager)
        {
            // ICCCM: a window manager's own configure says where the window is on the root.
            (int x, int y) = (Xcb.I16(xEvent, XField), Xcb.I16(xEvent, YField));
            movedOnScreen = (x, y) != (_x, _y);
            (_x, _y, _positionKnown) = (x, y, true);
        }
        else
        {
            _positionKnown = false; // relative to the window manager's frame: asked for when wanted
        }

        int width = Xcb.U16(xEvent, WidthField), height = Xcb.U16(xEvent, HeightField);
        if (width != _width || height != _height)
        {
            (_width, _height) = (width, height);
            SetFrameExtents();
            if (IsShown)
            {
                QueueSizeChange(force: false);
            }
        }
        else if (movedOnScreen && IsShown)
        {
            X11Connection.Enqueue(new PlatformEvent { Kind = PlatformEventKind.WindowStateChanged, WindowId = Id });
        }

        if (IsRestored)
        {
            _restored = CurrentBounds();
        }

        (int windowX, int windowY) = Position;
        uint display = X11Connection.MonitorAt(windowX + (_width / 2), windowY + (_height / 2)).Id;
        if (display != _display)
        {
            bool moved = _display != 0;
            _display = display;
            if (moved && IsShown)
            {
                X11Connection.Enqueue(new PlatformEvent { Kind = PlatformEventKind.DisplayChanged, WindowId = Id });
            }
        }
    }

    private void OnProtocol(byte* xEvent)
    {
        uint protocol = Xcb.U32(xEvent, 12);
        if (protocol == X11Atoms.WmDeleteWindow)
        {
            X11Connection.Trace("WM_DELETE_WINDOW");
            X11Connection.Enqueue(new PlatformEvent { Kind = PlatformEventKind.CloseRequested, WindowId = Id });
        }
        else if (protocol == X11Atoms.NetWmPing)
        {
            // _NET_WM_PING: the same message back, to the root, says the app still answers.
            byte* reply = stackalloc byte[32];
            new ReadOnlySpan<byte>(xEvent, 32).CopyTo(new Span<byte>(reply, 32));
            reply[0] = X11Connection.ClientMessage;
            *(uint*)(reply + 4) = X11Connection.Root;
            const uint SubstructureNotifyRedirect = 0x80000 | 0x100000;
            Xcb.xcb_send_event(X11Connection.Connection, 0, X11Connection.Root, SubstructureNotifyRedirect, reply);
            Xcb.xcb_flush(X11Connection.Connection);
        }
    }

    // _NET_WM_STATE changed: maximized and full screen windows have no shadow's margin.
    private void ReadState()
    {
        if (_withdrawn)
        {
            return;
        }

        uint[] states = X11Connection.ReadAtoms(Handle, X11Atoms.NetWmState);
        bool maximized = states.Contains(X11Atoms.NetWmStateMaximizedVert)
            && states.Contains(X11Atoms.NetWmStateMaximizedHorz);
        bool fullscreen = states.Contains(X11Atoms.NetWmStateFullscreen);
        bool hidden = states.Contains(X11Atoms.NetWmStateHidden);
        bool above = states.Contains(X11Atoms.NetWmStateAbove);
        if (maximized == _maximized && fullscreen == _fullscreen && hidden == _hidden && above == _above)
        {
            return;
        }

        bool minimised = hidden && !_hidden;
        (_maximized, _fullscreen, _hidden, _above) = (maximized, fullscreen, hidden, above);
        float margin = _ownShadow && !maximized && !fullscreen ? Style.Margin : 0;
        if (margin != _margin)
        {
            _margin = margin;
            SetFrameExtents();
            SetSizeHints();
        }

        if (IsShown)
        {
            if (minimised)
            {
                // Nothing drawn is seen: the app draws no more until it's shown again, when it's exposed.
                X11Connection.Enqueue(new PlatformEvent { Kind = PlatformEventKind.Hidden, WindowId = Id });
            }

            QueueSizeChange(force: false);
            X11Connection.Enqueue(new PlatformEvent { Kind = PlatformEventKind.WindowStateChanged, WindowId = Id });
        }
    }

    /// <summary>Xft.dpi changed: the window's logical size stays, its pixels and its margin's follow.</summary>
    internal void ScaleChanged()
    {
        (int width, int height) = PixelSize;
        float logicalWidth = width / _scale, logicalHeight = height / _scale;
        _scale = X11Connection.Scale;
        int margins = 2 * Inset;
        SetFrameExtents(); // first: a window manager keeps the size inside them as they change
        uint* size = stackalloc uint[2];
        (size[0], size[1]) = ((uint)(Physical(logicalWidth) + margins), (uint)(Physical(logicalHeight) + margins));
        const ushort WidthHeight = 0x4 | 0x8;
        Xcb.xcb_configure_window(X11Connection.Connection, Handle, WidthHeight, size);
        SetSizeHints();
        if (IsShown)
        {
            QueueSizeChange(force: false);
        }
    }

    private void QueueSizeChange(bool force)
    {
        (int width, int height) = PixelSize;
        int inset = Inset;
        float scale = _scale;
        var platformEvent = new PlatformEvent
        {
            WindowId = Id,
            Width = width,
            Height = height,
            Scale = scale,
            Inset = inset,
            Timestamp = Stopwatch.GetTimestamp(),
        };
        bool unchanged = width == _lastWidth && height == _lastHeight && scale == _lastScale && inset == _lastInset;
        if (unchanged && !force)
        {
            if (_hidden)
            {
                return; // an exposed window is drawn again
            }

            platformEvent.Kind = PlatformEventKind.Exposed;
            X11Connection.Enqueue(platformEvent);
            return;
        }

        (_lastWidth, _lastHeight, _lastScale, _lastInset) = (width, height, scale, inset);
        platformEvent.Kind = PlatformEventKind.Resized;
        X11Connection.Enqueue(platformEvent);
        if (_hidden)
        {
            // A resize shows the window: this one is still minimised.
            X11Connection.Enqueue(new PlatformEvent { Kind = PlatformEventKind.Hidden, WindowId = Id });
        }
    }

    internal void TakeWakes()
    {
        int wakes = Interlocked.Exchange(ref _wakes, 0);
        if ((wakes & WakePresentation) != 0)
        {
            X11Connection.Enqueue(new PlatformEvent { Kind = PlatformEventKind.PresentationChanged, WindowId = Id });
        }

        if ((wakes & WakePlainBit) != 0)
        {
            X11Connection.Enqueue(new PlatformEvent { Kind = PlatformEventKind.Wake, WindowId = Id });
        }
    }

    /// <summary>Physical px of transparent margin round the window on each side, where the app draws its shadow.
    /// </summary>
    public int Inset => (int)MathF.Round(_margin * _scale);

    public float Scale => _scale;

    /// <summary>The window's pixels, inside its margin.</summary>
    public (int Width, int Height) PixelSize => (Math.Max(0, _width - (2 * Inset)), Math.Max(0, _height - (2 * Inset)));

    /// <summary>The window's top-left on the screen (physical px), inside its margin.</summary>
    public (int X, int Y) Position
    {
        get
        {
            if (!_positionKnown && _mapped)
            {
                nint connection = X11Connection.Connection;
                uint cookie = Xcb.xcb_translate_coordinates(connection, Handle, X11Connection.Root, 0, 0);
                byte* reply = Xcb.xcb_translate_coordinates_reply(connection, cookie, null);
                if (reply != null)
                {
                    const int XField = 12, YField = 14;
                    (_x, _y, _positionKnown) = (Xcb.I16(reply, XField), Xcb.I16(reply, YField), true);
                    Libc.free(reply);
                }
            }

            return (_x + Inset, _y + Inset);
        }
    }

    public uint DisplayId => _display;

    public string DisplayName => X11Connection.MonitorAt(_x + (_width / 2), _y + (_height / 2)).Name;

    public float RefreshRate => X11Connection.MonitorAt(_x + (_width / 2), _y + (_height / 2)).RefreshRate;

    public nint NativeHandle => (nint)Handle;

    public NativeSurface GetNativeSurface() => new(NativeSurfaceKind.Xcb, X11Connection.Connection, (nint)Handle);

    /// <summary>A point in the X window (physical px, margin included) in the window's logical coordinates.</summary>
    internal (float X, float Y) ToWindow(float x, float y) => ((x - Inset) / _scale, (y - Inset) / _scale);

    /// <summary>How far a wheel notch scrolls across and down, logical px.</summary>
    internal (float Across, float Down) WheelSteps
    {
        get
        {
            (int width, int height) = PixelSize;
            return (WheelStep.NotchPixels(WheelStep.DefaultLines, width / _scale),
                WheelStep.NotchPixels(WheelStep.DefaultLines, height / _scale));
        }
    }

    private FrameEdge EdgeAt(float x, float y)
    {
        if (_margin == 0 || !_resizable)
        {
            return FrameEdge.None;
        }

        (int width, int height) = PixelSize;
        return Style.EdgeAt(x, y, width / _scale, height / _scale);
    }

    /// <summary>The pointer moved over the window: over the frame's edge it shows which way it resizes.</summary>
    internal void PointerAt(float x, float y)
    {
        PointerCursor cursor = EdgeAt(x, y) switch
        {
            FrameEdge.Left or FrameEdge.Right => PointerCursor.ResizeHorizontal,
            FrameEdge.Top or FrameEdge.Bottom => PointerCursor.ResizeVertical,
            FrameEdge.TopLeft or FrameEdge.BottomRight => PointerCursor.ResizeDiagonalDown,
            FrameEdge.TopRight or FrameEdge.BottomLeft => PointerCursor.ResizeDiagonalUp,
            _ => PointerCursor.Default,
        };
        X11Connection.SetEdgeCursor(cursor);
    }

    /// <summary>A press at the frame's edge: the window manager resizes the window from it. False anywhere else.
    /// </summary>
    internal bool BeginResizeAt(float x, float y)
    {
        // _NET_WM_MOVERESIZE's directions, clockwise from the top-left; 8 moves.
        uint direction = EdgeAt(x, y) switch
        {
            FrameEdge.TopLeft => 0,
            FrameEdge.Top => 1,
            FrameEdge.TopRight => 2,
            FrameEdge.Right => 3,
            FrameEdge.BottomRight => 4,
            FrameEdge.Bottom => 5,
            FrameEdge.BottomLeft => 6,
            FrameEdge.Left => 7,
            _ => uint.MaxValue,
        };
        return direction != uint.MaxValue && MoveResize(direction);
    }

    // Hands the held pointer to the window manager to move or resize the window from where it was pressed.
    private bool MoveResize(uint direction)
    {
        if (!X11Connection.Supports(X11Atoms.NetWmMoveResize))
        {
            return false;
        }

        const uint LeftButton = 1, FromApplication = 1;
        Xcb.xcb_ungrab_pointer(X11Connection.Connection, X11Connection.LastTime); // the press's grab, which it needs
        X11Connection.SendToWindowManager(
            Handle, X11Atoms.NetWmMoveResize, (uint)X11Connection.PressRootX, (uint)X11Connection.PressRootY,
            direction, LeftButton, FromApplication);
        return true;
    }

    /// <summary>Maps the window and waits (up to a second) for the server to say it is.</summary>
    public void Show()
    {
        if (IsShown)
        {
            return;
        }

        SetInitialState();
        _withdrawn = false;
        Xcb.xcb_map_window(X11Connection.Connection, Handle);
        Xcb.xcb_flush(X11Connection.Connection);
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
        while (!_mapped && Stopwatch.GetTimestamp() < deadline)
        {
            X11Connection.Pump(20);
        }

        IsShown = true;
        QueueSizeChange(force: true);
    }

    // Hidden by the app: the window manager has taken its state off it, which is put back as it's shown.
    private bool _withdrawn;

    public void Hide()
    {
        if (!IsShown)
        {
            return;
        }

        WindowBounds bounds = Bounds;
        bool floating = !_maximized && !_fullscreen;
        (IsShown, _mapped, _withdrawn) = (false, false, true);
        Xcb.xcb_unmap_window(X11Connection.Connection, Handle);
        TellWithdrawn();
        if (floating)
        {
            // It comes back where it was, not where the window manager would put a new window.
            SetBounds(bounds);
        }

        Xcb.xcb_flush(X11Connection.Connection);
    }

    // ICCCM 4.1.4: a window is withdrawn, not minimised, by unmapping it and saying so to the root as well, which
    // reaches a window manager that had it unmapped already.
    private void TellWithdrawn()
    {
        const byte UnmapNotify = 18;
        const uint SubstructureNotifyRedirect = 0x80000 | 0x100000;
        byte* notice = stackalloc byte[32];
        new Span<byte>(notice, 32).Clear();
        notice[0] = UnmapNotify;
        *(uint*)(notice + 4) = X11Connection.Root;
        *(uint*)(notice + 8) = Handle;
        Xcb.xcb_send_event(X11Connection.Connection, 0, X11Connection.Root, SubstructureNotifyRedirect, notice);
    }

    // _NET_WM_STATE before the window is mapped: the window manager reads it as the window's first state.
    private void SetInitialState()
    {
        var states = new List<uint>();
        if (_maximized)
        {
            states.Add(X11Atoms.NetWmStateMaximizedVert);
            states.Add(X11Atoms.NetWmStateMaximizedHorz);
            _maximized = false; // known once the window manager says so
        }

        if (_modal)
        {
            states.Add(X11Atoms.NetWmStateModal);
        }

        if (_above)
        {
            states.Add(X11Atoms.NetWmStateAbove);
            _above = false; // known once the window manager says so
        }

        if (_fullscreen)
        {
            states.Add(X11Atoms.NetWmStateFullscreen);
            _fullscreen = false; // known once the window manager says so
        }

        if (states.Count > 0)
        {
            X11Connection.SetProperty(Handle, X11Atoms.NetWmState, X11Atoms.Atom, [.. states]);
        }
    }

    /// <summary>Asks the window manager to bring the window forward and give it focus (_NET_ACTIVE_WINDOW).</summary>
    public void Raise()
    {
        const uint FromApplication = 1;
        uint active = X11Connection.KeyboardFocus?.Handle ?? 0;
        X11Connection.SendToWindowManager(
            Handle, X11Atoms.NetActiveWindow, FromApplication, X11Connection.LastTime, active);
    }

    /// <summary>
    /// A child window over <paramref name="parent"/> (WM_TRANSIENT_FOR; none: on its own again); a modal one is a
    /// dialog the window manager keeps its parent behind (_NET_WM_STATE_MODAL).
    /// </summary>
    public void SetParent(IPlatformWindow? parent, bool modal)
    {
        if (parent is X11Window window)
        {
            X11Connection.SetProperty(Handle, X11Atoms.WmTransientFor, X11Atoms.Window, [window.Handle]);
        }
        else
        {
            Xcb.xcb_delete_property(X11Connection.Connection, Handle, X11Atoms.WmTransientFor);
        }

        bool isModal = modal && parent is X11Window;
        uint type = isModal ? X11Atoms.NetWmWindowTypeDialog : X11Atoms.NetWmWindowTypeNormal;
        X11Connection.SetProperty(Handle, X11Atoms.NetWmWindowType, X11Atoms.Atom, [type]);
        if (isModal == _modal)
        {
            return;
        }

        _modal = isModal;
        if (IsShown)
        {
            const uint Remove = 0, Add = 1, FromApplication = 1;
            X11Connection.SendToWindowManager(
                Handle, X11Atoms.NetWmState, isModal ? Add : Remove, X11Atoms.NetWmStateModal, 0, FromApplication);
        }
    }

    public void SetMinimumSize(int width, int height)
    {
        if (_resizable)
        {
            (_minWidth, _minHeight) = (width, height);
            SetSizeHints();
        }
    }

    /// <summary>
    /// _NET_WM_ICON: its width, height and pixels, each a cardinal, alpha red green blue from the high byte down,
    /// rows top to bottom, alpha not premultiplied.
    /// </summary>
    public static uint[] IconData(int width, int height, ReadOnlySpan<byte> rgba)
    {
        uint[] data = new uint[2 + (width * height)];
        (data[0], data[1]) = ((uint)width, (uint)height);
        for (int pixel = 0; pixel < width * height; pixel++)
        {
            int at = pixel * 4;
            data[2 + pixel] = ((uint)rgba[at + 3] << 24) | ((uint)rgba[at] << 16) | ((uint)rgba[at + 1] << 8)
                | rgba[at + 2];
        }

        return data;
    }

    /// <summary>The window's icon (_NET_WM_ICON), for the title bar, the task bar and the switcher.</summary>
    public bool SetIcon(int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (_closed || width <= 0 || height <= 0 || rgba.Length < width * height * 4)
        {
            return false;
        }

        X11Connection.SetProperty(Handle, X11Atoms.NetWmIcon, X11Atoms.Cardinal, IconData(width, height, rgba));
        Xcb.xcb_flush(X11Connection.Connection);
        return true;
    }

    public void SetTitle(string title)
    {
        X11Connection.SetText(Handle, X11Atoms.NetWmName, X11Atoms.Utf8String, title);
        X11Connection.SetText(Handle, X11Atoms.WmName, X11Atoms.Utf8String, title);
        Xcb.xcb_flush(X11Connection.Connection);
    }

    public void Wake()
    {
        Interlocked.Or(ref _wakes, WakePresentation);
        X11Connection.WakeFromAnyThread();
    }

    public void WakePlain()
    {
        Interlocked.Or(ref _wakes, WakePlainBit);
        X11Connection.WakeFromAnyThread();
    }

    public void BeforePresent(int pixelWidth, int pixelHeight)
    {
    }

    public void AfterPresent()
    {
    }

    // Controls of a frame of the app's own ------------------------------------------------------------------------

    public bool IsMaximized => _maximized && !_fullscreen;

    private bool IsRestored => !_maximized && !_fullscreen && !_hidden;

    public WindowBounds RestoredBounds => IsRestored ? CurrentBounds() : _restored;

    public WindowBounds Bounds => CurrentBounds();

    // Where the window is: its top-left on the screen, physical px, and its size, logical px.
    private WindowBounds CurrentBounds()
    {
        (int width, int height) = PixelSize;
        (int x, int y) = Position;
        return new(x, y, (int)MathF.Round(width / _scale), (int)MathF.Round(height / _scale));
    }

    public WindowState State
    {
        get
        {
            if (_hidden)
            {
                return WindowState.Minimized;
            }

            if (_fullscreen)
            {
                return WindowState.FullScreen;
            }

            return _maximized ? WindowState.Maximized : WindowState.Normal;
        }
    }

    public void SetState(WindowState state)
    {
        const uint Remove = 0, Add = 1, FromApplication = 1;
        if (state == WindowState.Minimized)
        {
            Minimize();
            return;
        }

        if (_hidden)
        {
            Raise(); // a minimised window comes back as it is activated
        }

        if (_fullscreen != (state == WindowState.FullScreen))
        {
            X11Connection.SendToWindowManager(
                Handle, X11Atoms.NetWmState, _fullscreen ? Remove : Add, X11Atoms.NetWmStateFullscreen, 0,
                FromApplication);
        }

        bool maximize = state == WindowState.Maximized;
        if (_maximized != maximize && state != WindowState.FullScreen)
        {
            X11Connection.SendToWindowManager(
                Handle, X11Atoms.NetWmState, maximize ? Add : Remove, X11Atoms.NetWmStateMaximizedVert,
                X11Atoms.NetWmStateMaximizedHorz, FromApplication);
        }
    }

    public void SetBounds(WindowBounds bounds)
    {
        if (!IsRestored)
        {
            _restored = bounds with { X = bounds.X ?? _restored.X, Y = bounds.Y ?? _restored.Y };
            return;
        }

        const ushort Left = 0x1, Top = 0x2, Width = 0x4, Height = 0x8; // XCB_CONFIG_WINDOW_X, _Y, _WIDTH, _HEIGHT
        uint* values = stackalloc uint[4];
        int count = 0;
        ushort mask = 0;
        if (bounds.X is int x && bounds.Y is int y)
        {
            mask |= Left | Top;
            values[count++] = (uint)(x - Inset);
            values[count++] = (uint)(y - Inset);
            (_x, _y) = (x - Inset, y - Inset);
            _positionGiven = true;
        }

        int width = Physical(Math.Max(1, bounds.Width)) + (2 * Inset);
        int height = Physical(Math.Max(1, bounds.Height)) + (2 * Inset);
        mask |= Width | Height;
        values[count++] = (uint)width;
        values[count] = (uint)height;
        Xcb.xcb_configure_window(X11Connection.Connection, Handle, mask, values);
        if (!IsShown)
        {
            // Before it is mapped, the size it opens at: no configure comes back for it yet.
            (_width, _height) = (width, height);
            SetSizeHints();
        }

        Xcb.xcb_flush(X11Connection.Connection);
    }

    public bool TopMost => _above;

    public void SetTopMost(bool topMost)
    {
        const uint Remove = 0, Add = 1, FromApplication = 1;
        if (!IsShown)
        {
            _above = topMost; // set as the window is mapped
            return;
        }

        X11Connection.SendToWindowManager(
            Handle, X11Atoms.NetWmState, topMost ? Add : Remove, X11Atoms.NetWmStateAbove, 0, FromApplication);
    }

    public bool BeginResize(FrameEdge edge)
    {
        // _NET_WM_MOVERESIZE's directions, clockwise from the top-left.
        uint direction = edge switch
        {
            FrameEdge.TopLeft => 0,
            FrameEdge.Top => 1,
            FrameEdge.TopRight => 2,
            FrameEdge.Right => 3,
            FrameEdge.BottomRight => 4,
            FrameEdge.Bottom => 5,
            FrameEdge.BottomLeft => 6,
            FrameEdge.Left => 7,
            _ => uint.MaxValue,
        };
        if (direction == uint.MaxValue || !_resizable || !IsRestored || !X11Connection.LeftHeld)
        {
            return false;
        }

        X11Connection.EndPress();
        return MoveResize(direction);
    }

    public ScreenInfo Screen
    {
        get
        {
            X11Connection.MonitorArea monitor = X11Connection.MonitorBoundsAt(_x + (_width / 2), _y + (_height / 2));
            if (monitor.Width == 0)
            {
                return new ScreenInfo(DisplayName, _scale, RefreshRate, null, null);
            }

            WindowBounds Logical(int x, int y, int width, int height) =>
                new(x, y, (int)MathF.Round(width / _scale), (int)MathF.Round(height / _scale));
            return new ScreenInfo(
                DisplayName, _scale, RefreshRate, Logical(monitor.X, monitor.Y, monitor.Width, monitor.Height),
                Logical(monitor.WorkX, monitor.WorkY, monitor.WorkWidth, monitor.WorkHeight));
        }
    }

    public void RequestAttention()
    {
        const uint Add = 1, FromApplication = 1;
        X11Connection.SendToWindowManager(
            Handle, X11Atoms.NetWmState, Add, X11Atoms.NetWmStateDemandsAttention, 0, FromApplication);
    }

    public void SetButtons(bool minimize, bool maximize)
    {
        (_minimizeButton, _maximizeButton) = (minimize, maximize);
        SetMotifHints();
    }

    public void SetMaximumSize(int width, int height)
    {
        (_maxWidth, _maxHeight) = (width, height);
        SetSizeHints();
    }

    public void Minimize()
    {
        const uint Iconic = 3;
        X11Connection.SendToWindowManager(Handle, X11Atoms.WmChangeState, Iconic);
    }

    public void ToggleMaximize()
    {
        const uint Remove = 0, Add = 1, FromApplication = 1;
        X11Connection.SendToWindowManager(
            Handle, X11Atoms.NetWmState, _maximized ? Remove : Add, X11Atoms.NetWmStateMaximizedVert,
            X11Atoms.NetWmStateMaximizedHorz, FromApplication);
    }

    public bool BeginMove()
    {
        const uint Move = 8;
        if (!X11Connection.LeftHeld)
        {
            return false;
        }

        X11Connection.EndPress();
        return MoveResize(Move);
    }

    public bool ShowWindowMenu(float x, float y)
    {
        if (!X11Connection.Supports(X11Atoms.GtkShowWindowMenu))
        {
            return false;
        }

        // _GTK_SHOW_WINDOW_MENU: the pointer device (the core pointer), and where on the root the menu opens.
        const uint CorePointer = 2;
        (int windowX, int windowY) = Position;
        uint rootX = (uint)(windowX + Physical(x)), rootY = (uint)(windowY + Physical(y));
        Xcb.xcb_ungrab_pointer(X11Connection.Connection, X11Connection.LastTime);
        X11Connection.SendToWindowManager(Handle, X11Atoms.GtkShowWindowMenu, CorePointer, rootX, rootY);
        return true;
    }

    // Text, the clipboard and the cursor --------------------------------------------------------------------------

    public void StartTextInput() => X11Connection.SetTextInput(true);

    public void StopTextInput() => X11Connection.SetTextInput(false);

    public void SetTextInputArea(RectF area, float caretX)
    {
    }

    public bool SetClipboardText(ReadOnlySpan<char> text) => X11Connection.SetSelection(X11Atoms.Clipboard, text, []);

    public bool SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html) =>
        X11Connection.SetSelection(X11Atoms.Clipboard, text, html);

    public int GetClipboardText(ref char[] buffer) =>
        X11Connection.GetSelection(X11Atoms.Clipboard, ref buffer, html: false);

    public int GetClipboardHtml(ref char[] buffer) =>
        X11Connection.GetSelection(X11Atoms.Clipboard, ref buffer, html: true);

    public IReadOnlyList<string> GetClipboardFiles() =>
        UriList.Files(X11Connection.GetClipboardData(UriList.Type));

    public byte[]? GetClipboardImage() => X11Connection.GetClipboardData("image/png", "image/bmp", "image/jpeg");

    public bool SetClipboardImage(RgbaImage picture) =>
        X11Connection.SetSelection(X11Atoms.Clipboard, [], [], Png.Encode(picture));

    public void SetPrimarySelection(ReadOnlySpan<char> text) =>
        X11Connection.SetSelection(X11Atoms.Primary, text, []);

    public int GetPrimarySelection(ref char[] buffer) =>
        X11Connection.GetSelection(X11Atoms.Primary, ref buffer, html: false);

    public void SetCursor(PointerCursor cursor) => X11Connection.SetCursor(cursor);

    /// <summary>The window as another client names it to put a dialog over it (a portal's parent_window).</summary>
    public string PortalParent() => "x11:" + Handle.ToString("x", System.Globalization.CultureInfo.InvariantCulture);

    public void Dispose()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        X11Connection.RemoveWindow(this);
        Xcb.xcb_destroy_window(X11Connection.Connection, Handle);
        if (_colormap != 0)
        {
            Xcb.xcb_free_colormap(X11Connection.Connection, _colormap);
        }

        Xcb.xcb_flush(X11Connection.Connection);
    }

    public static bool WaitAny(out PlatformEvent platformEvent, int timeoutMs) =>
        X11Connection.WaitAny(out platformEvent, timeoutMs);

    public static bool PollAny(out PlatformEvent platformEvent) => X11Connection.PollAny(out platformEvent);

    /// <summary>Whether an X server is there (connects on first use).</summary>
    public static bool Available => X11Connection.Connect();
}
