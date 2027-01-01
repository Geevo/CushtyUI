using System.Diagnostics;
using CushtyUI.Diagnostics;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.Wayland;

/// <summary>
/// A window on Wayland, made with libwayland directly: an <c>xdg_toplevel</c> surface the renderer draws into. A
/// frame of the app's own (<see cref="WindowFrame.Custom"/>) has a transparent margin round it for its shadow, the
/// window's geometry set inside it; the system's frame is the compositor's (xdg-decoration). Sizes are logical px,
/// scaled by the compositor's preferred scale (fractional-scale-v1) through a viewport.
/// <para>Each configure is acked by the render thread with the frame drawn for its size (<see cref="BeforePresent"/>),
/// in the commit that carries the frame, the window's geometry and the viewport with it, so the compositor never
/// shows a frame at a size it wasn't drawn for, and moves the window by the edge being dragged.</para>
/// </summary>
internal sealed unsafe partial class WaylandWindow : IPlatformWindow
{
    private LinuxWebViews? _webViews;

    /// <inheritdoc/>
    IWebViewHost? IWindowControls.WebViews => _webViews ??= new LinuxWebViews(this);

    private static uint s_nextId = 1;
    private static readonly FrameStyle Style = FrameStyle.Current;

    /// <summary>
    /// The app's identifier for the desktop (xdg_toplevel's app_id), set before the first window; null for the
    /// executable's name.
    /// </summary>
    public static string? AppId { get; set; }

    // X11's WM_CLASS falls back the same way. With no app_id the desktop can't match a window to the app's .desktop
    // file, and a script or rule that picks windows by it finds none.
    private static string DesktopAppId => AppId is { Length: > 0 } id ? id : Process.GetCurrentProcess().ProcessName;

    private readonly nint _surface, _viewport, _fractionalScale;
    private nint _xdgSurface, _toplevel, _decoration; // made again when the window is hidden
    private string _title;
    private readonly bool _ownShadow, _resizable;
    private int _width, _height; // the window, logical px, from the last configure
    private float _margin; // the shadow's margin round it, logical px; 0 while maximized, tiled or full screen
    private float _scale = 1;
    private bool _maximized, _fullscreen, _resizing, _maximizeAfterFirstFrame, _closed;

    // Hidden: suspended by the compositor, or minimised by the app and not yet made active again. xdg-shell says
    // nothing of minimising, and KWin suspends a window only once its animation of it has ended, a quarter second on.
    private bool _hidden, _minimised;
    private int _maxWidth, _maxHeight; // logical px, 0 for none
    private nint _output;
    private int _wakes; // WakePresentation | WakePlain, set from any thread
    private const int WakePresentation = 1, WakePlainBit = 2;
    private int _lastWidth = -1, _lastHeight = -1, _lastInset = -1;
    private float _lastScale = -1;

    // A configure as it comes: the toplevel's size and states, then the surface's serial that ends it.
    private int _configureWidth, _configureHeight;
    private bool _configureFloating, _configured;

    // The room a window should fit in, the work area's size (xdg_toplevel.configure_bounds), 0 where not said; and
    // the smallest the app lets the window be.
    private int _boundsWidth, _boundsHeight, _minWidth, _minHeight;

    // The configures not acked yet, each with the surface size (logical) it asks for, and what was sent last, all for
    // the render thread, under _frameLock.
    private readonly Lock _frameLock = new();
    private readonly (uint Serial, int Width, int Height, int Margin)[] _serials = new (uint, int, int, int)[16];
    private int _serialCount;
    private uint _ackedSerial;
    private int _sentWidth, _sentHeight, _sentMargin = -1;

    public uint Id { get; }

    public string VideoDriver => "wayland";

    public WindowFrame Frame { get; }

    public bool IsShown { get; private set; }

    public bool DrawsOnlyOnceShown => true;

    /// <summary>The file dialogs over this window (the desktop portal's, set by the host).</summary>
    public IFileDialogHost FileDialogs { get; set; } = NoFileDialogs.Instance;

    /// <summary>
    /// What the compositor lets the window do (wm_capabilities): never placed nor kept on top, as Wayland leaves both
    /// to the compositor; a resize from an edge the app draws where there is a seat; attention where xdg-activation is.
    /// </summary>
    public WindowCapabilities Capabilities
    {
        get
        {
            if (IsLayer)
            {
                return WindowCapabilities.Hide; // the rest is for the windows it's part of the desktop of
            }

            WindowCapabilities capabilities = _compositorCapabilities;
            capabilities |= WindowCapabilities.Hide;
            capabilities |= WaylandConnection.Seat != 0 ? WindowCapabilities.Resize : WindowCapabilities.None;
            capabilities |= WaylandConnection.Activation != 0 ? WindowCapabilities.Attention : WindowCapabilities.None;
            return capabilities;
        }
    }

    private WindowCapabilities _compositorCapabilities =
        WindowCapabilities.WindowMenu | WindowCapabilities.Maximize | WindowCapabilities.FullScreen
        | WindowCapabilities.Minimize;

    /// <summary>Opens a window, hidden until <see cref="Show"/>; needs <see cref="WaylandConnection.Connect"/>.
    /// </summary>
    public WaylandWindow(
        string title, WindowBounds placement, bool resizable, WindowFrame frame, bool maximized,
        LayerRequest? layer = null)
    {
        if (!WaylandConnection.Connect())
        {
            throw new InvalidOperationException("No Wayland compositor answered (WAYLAND_DISPLAY).");
        }

        Id = s_nextId++;
        _layer = WaylandConnection.LayerShell != 0 ? layer : null;
        Frame = IsLayer ? WindowFrame.None : frame;
        _resizable = resizable && !IsLayer;
        _width = Math.Max(1, placement.Width);
        _height = Math.Max(1, placement.Height);
        _maximizeAfterFirstFrame = maximized && !IsLayer;
        _ownShadow = Frame == WindowFrame.Custom;
        _margin = _ownShadow ? Style.Margin : 0;
        _scale = WaylandConnection.ScaleOf(0);

        _surface = Wl.Create(WaylandConnection.Compositor, 0, WaylandProtocols.Surface, [default]);
        WaylandConnection.Listen(_surface, WaylandObject.Surface, Id);
        WaylandConnection.AddWindow(this, _surface);
        _title = title;
        MakeRole();
        if (WaylandConnection.Viewporter != 0)
        {
            _viewport = Wl.Create(
                WaylandConnection.Viewporter, 1, WaylandProtocols.Viewport, [default, WlArgument.Of(_surface)]);
            if (WaylandConnection.FractionalScaleManager != 0)
            {
                _fractionalScale = Wl.Create(
                    WaylandConnection.FractionalScaleManager, 1, WaylandProtocols.FractionalScale,
                    [default, WlArgument.Of(_surface)]);
                WaylandConnection.Listen(_fractionalScale, WaylandObject.FractionalScale, Id);
            }
        }

        if (_viewport == 0)
        {
            _scale = MathF.Max(1, MathF.Round(_scale)); // whole buffer scales only, without a viewport
            Wl.Request(_surface, 8, [WlArgument.Of((int)_scale)]);
        }
    }

    private void MakeRole()
    {
        if (_layer != null)
        {
            MakeLayerSurface(_layer);
        }
        else
        {
            MakeToplevel();
        }
    }

    // What makes the surface a window of the desktop's, with all the desktop is told of it before it's shown.
    private void MakeToplevel()
    {
        _xdgSurface = Wl.Create(
            WaylandConnection.WmBase, 2, WaylandProtocols.XdgSurface, [default, WlArgument.Of(_surface)]);
        WaylandConnection.Listen(_xdgSurface, WaylandObject.XdgSurface, Id);
        _toplevel = Wl.Create(_xdgSurface, 1, WaylandProtocols.XdgToplevel, [default]);
        WaylandConnection.Listen(_toplevel, WaylandObject.XdgToplevel, Id);
        SetTitle(_title);
        Wl.RequestText(_toplevel, 3, DesktopAppId);

        if (WaylandConnection.DecorationManager != 0)
        {
            _decoration = Wl.Create(
                WaylandConnection.DecorationManager, 1, WaylandProtocols.Decoration,
                [default, WlArgument.Of(_toplevel)]);
            const uint ClientSide = 1, ServerSide = 2;
            Wl.Request(_decoration, 1, [WlArgument.Of(Frame == WindowFrame.System ? ServerSide : ClientSide)]);
        }

        if (!_resizable)
        {
            SetSizeLimits(_width, _height, _width, _height);
        }
        else if (_minWidth > 0 || _minHeight > 0 || _maxWidth > 0 || _maxHeight > 0)
        {
            SetSizeLimits(_minWidth, _minHeight, _maxWidth, _maxHeight);
        }
    }

    private void DestroyRole()
    {
        DestroyLayerSurface();
        Wl.Destroy(_exported);
        Wl.Destroy(_dialog);
        Wl.Destroy(_decoration);
        Wl.Destroy(_toplevel);
        Wl.Destroy(_xdgSurface);
        _exported = _dialog = _decoration = _toplevel = _xdgSurface = 0;
        _exportedHandle = null;
    }

    // Main thread ---------------------------------------------------------------------------------------------------

    internal void OnEvent(WaylandObject kind, uint opcode, WlArgument* args)
    {
        switch (kind)
        {
            case WaylandObject.XdgToplevel:
                OnToplevel(opcode, args);
                break;
            case WaylandObject.LayerSurface:
                OnLayer(opcode, args);
                break;
            case WaylandObject.XdgSurface when opcode == 0:
                OnSurfaceConfigure(args[0].Unsigned);
                break;
            case WaylandObject.Surface:
                OnSurface(opcode, args);
                break;
            case WaylandObject.FractionalScale when opcode == 0:
                SetScale(args[0].Unsigned / 120f);
                break;
            case WaylandObject.Exported when opcode == 0: // handle
                _exportedHandle = Wl.Text((byte*)args[0].Pointer);
                break;
            case WaylandObject.ActivationToken when opcode == 0: // done(token)
                _activationToken = Wl.Text((byte*)args[0].Pointer);
                break;
            default:
                break;
        }
    }

    private void OnToplevel(uint opcode, WlArgument* args)
    {
        switch (opcode)
        {
            case 0: // configure(width, height, states)
                (_configureWidth, _configureHeight) = (args[0].Int, args[1].Int);
                var states = (WlArray*)args[2].Pointer;
                var values = new ReadOnlySpan<uint>(states->Data, (int)(states->Size / sizeof(uint)));
                const uint Maximized = 1, Fullscreen = 2, Resizing = 3, Activated = 4, TiledLeft = 5, TiledBottom = 8;
                const uint Suspended = 9;
                bool maximized = values.Contains(Maximized), fullscreen = values.Contains(Fullscreen), tiled = false;
                bool resizing = values.Contains(Resizing);
                foreach (uint state in values)
                {
                    tiled |= state is >= TiledLeft and <= TiledBottom;
                }

                bool changed = maximized != _maximized || fullscreen != _fullscreen || resizing != _resizing;
                (_maximized, _fullscreen, _resizing) = (maximized, fullscreen, resizing);
                _configureFloating = !maximized && !fullscreen && !tiled;
                if (changed && IsShown)
                {
                    WaylandConnection.Enqueue(new PlatformEvent
                    {
                        Kind = PlatformEventKind.WindowStateChanged,
                        WindowId = Id,
                    });
                }

                if (values.Contains(Activated))
                {
                    _minimised = false;
                }

                SetHidden(values.Contains(Suspended) || _minimised);

                break;
            case 1: // close
                WaylandConnection.Enqueue(new PlatformEvent { Kind = PlatformEventKind.CloseRequested, WindowId = Id });
                break;
            case 2: // configure_bounds(width, height)
                (_boundsWidth, _boundsHeight) = (args[0].Int, args[1].Int);
                break;
            case 3: // wm_capabilities(array)
                var capabilities = (WlArray*)args[0].Pointer;
                _compositorCapabilities = ParseCapabilities(
                    new ReadOnlySpan<uint>(capabilities->Data, (int)(capabilities->Size / sizeof(uint))));
                break;
            default:
                break;
        }
    }

    private static WindowCapabilities ParseCapabilities(ReadOnlySpan<uint> values)
    {
        WindowCapabilities capabilities = WindowCapabilities.None;
        foreach (uint value in values)
        {
            capabilities |= value switch
            {
                1 => WindowCapabilities.WindowMenu,
                2 => WindowCapabilities.Maximize,
                3 => WindowCapabilities.FullScreen,
                4 => WindowCapabilities.Minimize,
                _ => WindowCapabilities.None,
            };
        }

        return capabilities;
    }

    private void OnSurfaceConfigure(uint serial)
    {
        bool first = !_configured;
        _configured = true;
        _margin = _ownShadow && _configureFloating ? Style.Margin : 0;
        if (_configureWidth > 0 && _configureHeight > 0)
        {
            (_width, _height) = (_configureWidth, _configureHeight);
        }

        if (_configureFloating)
        {
            _floating = new WindowBounds(null, null, _width, _height);
        }
        else if (first && _resizable && _configureFloating)
        {
            (_width, _height) = FitBounds(_width, _height, _boundsWidth, _boundsHeight, _minWidth, _minHeight);
        }

        int margin = (int)_margin;
        lock (_frameLock)
        {
            (int surfaceWidth, int surfaceHeight) = (_width + (2 * margin), _height + (2 * margin));
            _serials[_serialCount++ % _serials.Length] = (serial, surfaceWidth, surfaceHeight, margin);
        }

        if (IsShown)
        {
            QueueSizeChange(force: false);
        }
    }

    private void OnSurface(uint opcode, WlArgument* args)
    {
        switch (opcode)
        {
            case 0: // enter(output)
                if (_output != args[0].Pointer)
                {
                    bool moved = _output != 0;
                    _output = args[0].Pointer;
                    if (_fractionalScale == 0 && Wl.wl_proxy_get_version(_surface) < 6)
                    {
                        SetScale(WaylandConnection.OutputOf(_output).Scale);
                    }

                    if (moved)
                    {
                        WaylandConnection.Enqueue(new PlatformEvent
                        {
                            Kind = PlatformEventKind.DisplayChanged,
                            WindowId = Id,
                        });
                    }
                }

                break;
            case 2 when _fractionalScale == 0: // preferred_buffer_scale(factor)
                SetScale(args[0].Int);
                break;
            default:
                break;
        }
    }

    private void SetScale(float scale)
    {
        if (scale <= 0 || scale == _scale)
        {
            return;
        }

        _scale = scale;
        WaylandConnection.ScaleChanged(this);
        if (_viewport == 0)
        {
            Wl.Request(_surface, 8, [WlArgument.Of((int)MathF.Round(scale))]); // set_buffer_scale
        }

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
                return; // the first frame once it's shown acks it
            }

            // A configure at the same size still wants a frame: the frame acks it.
            platformEvent.Kind = PlatformEventKind.Exposed;
            WaylandConnection.Enqueue(platformEvent);
            return;
        }

        (_lastWidth, _lastHeight, _lastScale, _lastInset) = (width, height, scale, inset);
        platformEvent.Kind = PlatformEventKind.Resized;
        WaylandConnection.Enqueue(platformEvent);
    }

    internal void TakeWakes()
    {
        int wakes = Interlocked.Exchange(ref _wakes, 0);
        if ((wakes & WakePresentation) != 0)
        {
            WaylandConnection.Enqueue(new PlatformEvent
            {
                Kind = PlatformEventKind.PresentationChanged,
                WindowId = Id,
            });
        }

        if ((wakes & WakePlainBit) != 0)
        {
            WaylandConnection.Enqueue(new PlatformEvent { Kind = PlatformEventKind.Wake, WindowId = Id });
        }
    }

    /// <summary>Physical px of transparent margin round the window on each side, where the app draws its shadow.
    /// </summary>
    public int Inset => (int)MathF.Round(_margin * _scale);

    // The margin in logical px as the app's coordinates use it.
    private float Offset => _margin == 0 ? 0 : Inset / _scale;

    public float Scale => _scale;

    /// <summary>The window's pixels, inside its margin.</summary>
    public (int Width, int Height) PixelSize
    {
        get
        {
            int margin = (int)_margin;
            int inset = Inset;
            int surfaceWidth = (int)MathF.Round((_width + (2 * margin)) * _scale);
            int surfaceHeight = (int)MathF.Round((_height + (2 * margin)) * _scale);
            return (Math.Max(0, surfaceWidth - (2 * inset)), Math.Max(0, surfaceHeight - (2 * inset)));
        }
    }

    /// <summary>Wayland doesn't tell a window where it is.</summary>
    public (int X, int Y) Position => (0, 0);

    public uint DisplayId => (uint)(_output & 0xFFFFFFF);

    public string DisplayName => WaylandConnection.OutputOf(_output).Name;

    public float RefreshRate => WaylandConnection.OutputOf(_output).RefreshRate;

    public nint NativeHandle => _surface;

    public NativeSurface GetNativeSurface() => new(NativeSurfaceKind.Wayland, WaylandConnection.Display, _surface);

    /// <summary>A point on the surface (logical px, margin included) in the window's coordinates.</summary>
    internal (float X, float Y) ToWindow(float surfaceX, float surfaceY) => (surfaceX - Offset, surfaceY - Offset);

    internal (float X, float Y) ToSurface(float x, float y) => (x + Offset, y + Offset);

    /// <summary>How far a wheel notch scrolls across and down, logical px.</summary>
    internal (float Across, float Down) WheelSteps =>
        (WheelStep.NotchPixels(WheelStep.DefaultLines, _width), WheelStep.NotchPixels(WheelStep.DefaultLines, _height));

    private FrameEdge EdgeAt(float x, float y)
    {
        if (_margin == 0 || !_resizable)
        {
            return FrameEdge.None;
        }

        return Style.EdgeAt(x, y, _width, _height);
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
        WaylandConnection.SetEdgeCursor(cursor);
    }

    /// <summary>A press at the frame's edge: the compositor resizes the window from it. False anywhere else.</summary>
    internal bool BeginResizeAt(float x, float y) => ResizeFrom(EdgeAt(x, y));

    /// <inheritdoc/>
    public bool BeginResize(FrameEdge edge) =>
        _resizable && !_maximized && !_fullscreen && WaylandConnection.LeftHeld && ResizeFrom(edge);

    // Hands the held pointer to the compositor to resize the window from an edge.
    private bool ResizeFrom(FrameEdge edge)
    {
        uint edges = edge switch
        {
            FrameEdge.Top => 1,
            FrameEdge.Bottom => 2,
            FrameEdge.Left => 4,
            FrameEdge.TopLeft => 5,
            FrameEdge.BottomLeft => 6,
            FrameEdge.Right => 8,
            FrameEdge.TopRight => 9,
            FrameEdge.BottomRight => 10,
            _ => 0,
        };
        if (edges == 0 || WaylandConnection.Seat == 0)
        {
            return false;
        }

        Wl.Request(_toplevel, 6,
        [
            WlArgument.Of(WaylandConnection.Seat), WlArgument.Of(WaylandConnection.PressSerial), WlArgument.Of(edges),
        ]);
        return true;
    }

    /// <summary>Maps the window: the first commit, then the compositor's first configure, which gives its size.
    /// </summary>
    public void Show()
    {
        if (IsShown)
        {
            return;
        }

        if (_layerClosed)
        {
            // Made while there was no screen, or its screen went while it was hidden: a new one goes to another.
            DestroyRole();
            MakeRole();
        }

        Wl.Request(_surface, 6); // commit, with no buffer: asks for the first configure
        for (int round = 0; round < 50 && !_configured; round++)
        {
            Wl.wl_display_roundtrip(WaylandConnection.Display);
        }

        IsShown = true;
        QueueSizeChange(force: true);
        // The launcher's token (a notification, a dock, another app's window): the first window takes the focus it
        // was started with. Taken once, so the app's later windows and children don't reuse it.
        if (Environment.GetEnvironmentVariable(StartupToken) is { Length: > 0 } token)
        {
            Environment.SetEnvironmentVariable(StartupToken, null);
            Activate(token);
        }

        if (_fullscreenAsShown)
        {
            _fullscreenAsShown = false;
            SetState(WindowState.FullScreen);
        }
    }

    private bool _fullscreenAsShown;

    /// <summary>
    /// Unmaps the window: its surface is left with nothing in it. The desktop forgets all it was told of the window
    /// with that, so it is made anew, ready to be shown, on the same surface, which is what the renderer has.
    /// </summary>
    public void Hide()
    {
        if (!IsShown)
        {
            return;
        }

        IsShown = false;
        _maximizeAfterFirstFrame = IsMaximized;
        _fullscreenAsShown = _fullscreen;
        if ((_maximized || _fullscreen) && _floating.Width > 0)
        {
            (_width, _height) = (_floating.Width, _floating.Height);
        }

        _margin = _ownShadow ? Style.Margin : 0;
        _maximized = _fullscreen = _resizing = _hidden = _minimised = _configured = false;
        (_configureWidth, _configureHeight) = (0, 0);
        lock (_frameLock)
        {
            const uint Attach = 1, Commit = 6;
            Wl.Request(_surface, Attach, [WlArgument.Of((nint)0), WlArgument.Of(0), WlArgument.Of(0)]);
            Wl.Request(_surface, Commit);
            DestroyRole();
            _serialCount = 0;
            _ackedSerial = 0;
            (_sentWidth, _sentHeight, _sentMargin) = (0, 0, -1);
            MakeRole();
            SendIcon();
        }

        Wl.wl_display_flush(WaylandConnection.Display);
    }

    /// <summary>The variable an app finds the token in that it was started with.</summary>
    internal const string StartupToken = "XDG_ACTIVATION_TOKEN";

    /// <summary>
    /// Brings the window forward where the compositor lets it (xdg-activation): with a token for the last input the
    /// app had, which it gives when that input was recent and in the app's own window. Nothing without the protocol.
    /// </summary>
    public void Raise()
    {
        string? given = GivenToken;
        GivenToken = null;
        if (!IsLayer && (given ?? ActivationToken(withInput: true, DesktopAppId)) is { } token)
        {
            Activate(token);
        }
    }

    /// <summary>
    /// A token the desktop gave the app with a click outside its windows, on its icon in the tray: the next
    /// <see cref="Raise"/> uses it, as the app has had no input of its own to show for it.
    /// </summary>
    public static string? GivenToken { get; set; }

    // A token for the app's last input (its serial on the seat) in the window that has the keyboard, or this one;
    // without the input, a token that can only ask for attention. The app is the one it is for, null for one unknown.
    private string? ActivationToken(bool withInput, string? appId)
    {
        if (WaylandConnection.Activation == 0 || _closed)
        {
            return null;
        }

        const uint GetToken = 1, SetSerial = 0, SetAppId = 1, SetSurface = 2, Commit = 3, DestroyToken = 4;
        _activationToken = null;
        nint token = Wl.Create(WaylandConnection.Activation, GetToken, WaylandProtocols.ActivationToken, [default]);
        WaylandConnection.Listen(token, WaylandObject.ActivationToken, Id);
        if (withInput && WaylandConnection.InputSerial != 0 && WaylandConnection.Seat != 0)
        {
            WlArgument[] serial = [WlArgument.Of(WaylandConnection.InputSerial), WlArgument.Of(WaylandConnection.Seat)];
            Wl.Request(token, SetSerial, serial);
        }

        if (appId != null)
        {
            Wl.RequestText(token, SetAppId, appId);
        }

        nint focused = WaylandConnection.FocusedSurface;
        Wl.Request(token, SetSurface, [WlArgument.Of(focused != 0 ? focused : _surface)]);
        Wl.Request(token, Commit);
        for (int round = 0; round < 5 && _activationToken == null; round++)
        {
            Wl.wl_display_roundtrip(WaylandConnection.Display);
        }

        Wl.Destroy(token, DestroyToken);
        return _activationToken;
    }

    /// <summary>A token for an app that this one starts: a layer's too, as a desktop's icons and a panel start apps.
    /// </summary>
    public string? GetActivationToken() => ActivationToken(withInput: true, appId: null);

    private string? _activationToken;

    private void Activate(string token)
    {
        if (WaylandConnection.Activation == 0)
        {
            return;
        }

        const uint ActivateRequest = 2;
        byte[] text = Wl.Utf8(token);
        fixed (byte* tokenText = text)
        {
            WlArgument[] arguments = [WlArgument.Of((nint)tokenText), WlArgument.Of(_surface)];
            Wl.Request(WaylandConnection.Activation, ActivateRequest, arguments);
        }

        Wl.wl_display_flush(WaylandConnection.Display);
    }

    /// <summary>
    /// A child window over <paramref name="parent"/> (none: on its own again); a modal one holds its parent as a
    /// dialog does, where the compositor has xdg-dialog. Applied with the window's next frame.
    /// </summary>
    public void SetParent(IPlatformWindow? parent, bool modal)
    {
        if (IsLayer)
        {
            return; // it stays in its layer, over what the layer is over
        }

        const uint SetParentRequest = 1, GetDialog = 1, SetModal = 1, UnsetModal = 2;
        nint parentToplevel = parent is WaylandWindow window ? window._toplevel : 0;
        Wl.Request(_toplevel, SetParentRequest, [WlArgument.Of(parentToplevel)]);
        if (WaylandConnection.WmDialog == 0)
        {
            return;
        }

        if (_dialog == 0)
        {
            _dialog = Wl.Create(
                WaylandConnection.WmDialog, GetDialog, WaylandProtocols.Dialog, [default, WlArgument.Of(_toplevel)]);
        }

        Wl.Request(_dialog, modal && parentToplevel != 0 ? SetModal : UnsetModal);
    }

    private nint _dialog;

    public void SetMinimumSize(int width, int height)
    {
        if (_resizable)
        {
            (_minWidth, _minHeight) = (width, height);
            SetSizeLimits(width, height, _maxWidth, _maxHeight);
        }
    }

    public void SetMaximumSize(int width, int height)
    {
        if (_resizable)
        {
            (_maxWidth, _maxHeight) = (width, height);
            SetSizeLimits(_minWidth, _minHeight, width, height);
        }
    }

    /// <summary>
    /// The size a window opens at in the room the compositor gives it (configure_bounds, 0 where it gives none): no
    /// larger than the room, so it isn't drawn past the screen or under a panel, nor made smaller than its least size.
    /// Its shadow, outside the window, may go past the room.
    /// </summary>
    internal static (int Width, int Height) FitBounds(
        int width, int height, int boundsWidth, int boundsHeight, int minWidth, int minHeight)
    {
        int fittedWidth = boundsWidth > 0 ? Math.Min(width, Math.Max(boundsWidth, minWidth)) : width;
        int fittedHeight = boundsHeight > 0 ? Math.Min(height, Math.Max(boundsHeight, minHeight)) : height;
        return (fittedWidth, fittedHeight);
    }

    private void SetSizeLimits(int minWidth, int minHeight, int maxWidth, int maxHeight)
    {
        Wl.Request(_toplevel, 8, [WlArgument.Of(minWidth), WlArgument.Of(minHeight)]); // set_min_size
        Wl.Request(_toplevel, 7, [WlArgument.Of(maxWidth), WlArgument.Of(maxHeight)]); // set_max_size
    }

    /// <summary>
    /// The window's icon from pixels (xdg-toplevel-icon), where the compositor has the protocol; false without it,
    /// when the icon is the one the desktop file the app id names gives.
    /// </summary>
    public bool SetIcon(int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (IsLayer || WaylandConnection.IconManager == 0 || WaylandConnection.Shm == 0 || _closed || width <= 0
            || height <= 0 || rgba.Length < width * height * 4)
        {
            return false;
        }

        int side = Math.Max(width, height); // the protocol takes square icons: a wide one is centred in its square
        byte[] pixels = WaylandIcon.Square(rgba, width, height);
        nint buffer = WaylandIcon.Buffer(pixels, side);
        if (buffer == 0)
        {
            return false;
        }

        nint before = _iconBuffer;
        _iconBuffer = buffer;
        SendIcon();
        Wl.Destroy(before);
        Wl.wl_display_flush(WaylandConnection.Display);
        return true;
    }

    private void SendIcon()
    {
        if (_iconBuffer == 0)
        {
            return;
        }

        const uint CreateIcon = 1, SetIconRequest = 2, AddBuffer = 2;
        nint icon = Wl.Create(WaylandConnection.IconManager, CreateIcon, WaylandProtocols.Icon, [default]);
        Wl.Request(icon, AddBuffer, [WlArgument.Of(_iconBuffer), WlArgument.Of(1)]);
        Wl.Request(WaylandConnection.IconManager, SetIconRequest, [WlArgument.Of(_toplevel), WlArgument.Of(icon)]);
        Wl.Destroy(icon);
    }

    private nint _iconBuffer;

    /// <summary>The window's wl_surface.</summary>
    internal nint Surface => _surface;

    public void SetTitle(string title)
    {
        _title = title;
        if (!IsLayer)
        {
            Wl.RequestText(_toplevel, 2, title);
        }
    }

    public void Wake()
    {
        Interlocked.Or(ref _wakes, WakePresentation);
        WaylandConnection.WakeFromAnyThread();
    }

    public void WakePlain()
    {
        Interlocked.Or(ref _wakes, WakePlainBit);
        WaylandConnection.WakeFromAnyThread();
    }

    // Render thread ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// Called by the render thread just before it presents a frame of these pixels (the surface's): acks the configure
    /// it was drawn for, and sets the geometry and the viewport to it, all carried by the frame's commit.
    /// </summary>
    public void BeforePresent(int pixelWidth, int pixelHeight)
    {
        if (_closed)
        {
            return;
        }

        float scale = _scale;
        int width = (int)MathF.Round(pixelWidth / scale);
        int height = (int)MathF.Round(pixelHeight / scale);
        lock (_frameLock)
        {
            int margin = _sentMargin < 0 ? (int)_margin : _sentMargin;
            uint serial = 0;
            for (int i = _serialCount - 1; i >= 0 && i >= _serialCount - _serials.Length; i--)
            {
                (uint configured, int configuredWidth, int configuredHeight, int configuredMargin) =
                    _serials[i % _serials.Length];
                if (configured <= _ackedSerial)
                {
                    break;
                }

                if (configuredWidth == width && configuredHeight == height)
                {
                    serial = configured;
                    margin = configuredMargin;
                    break;
                }
            }

            if (serial != 0)
            {
                _ackedSerial = serial;
                const uint AckConfigure = 4, AckLayerConfigure = 6;
                (nint role, uint ack) = IsLayer ? (_layerSurface, AckLayerConfigure) : (_xdgSurface, AckConfigure);
                Wl.Request(role, ack, [WlArgument.Of(serial)]);
            }

            if (_viewport != 0)
            {
                Wl.Request(_viewport, 2, [WlArgument.Of(width), WlArgument.Of(height)]); // set_destination
            }

            if (width != _sentWidth || height != _sentHeight || margin != _sentMargin)
            {
                (_sentWidth, _sentHeight, _sentMargin) = (width, height, margin);
                SendGeometry(width, height, margin);
            }
        }
    }

    // The window's geometry in its surface, and the input region: the window and a little past it, where a press
    // takes the edge (Style.ResizeOutside), so the rest of the shadow lets presses through to what's under it.
    private void SendGeometry(int surfaceWidth, int surfaceHeight, int margin)
    {
        int width = Math.Max(1, surfaceWidth - (2 * margin));
        int height = Math.Max(1, surfaceHeight - (2 * margin));
        if (!IsLayer)
        {
            Wl.Request(_xdgSurface, 3,
            [
                WlArgument.Of(margin), WlArgument.Of(margin), WlArgument.Of(width), WlArgument.Of(height),
            ]);
        }

        nint region = 0;
        if (margin > 0)
        {
            region = Wl.Create(WaylandConnection.Compositor, 1, WaylandProtocols.Region, [default]);
            int reach = (int)Style.ResizeOutside;
            Wl.Request(region, 1,
            [
                WlArgument.Of(margin - reach), WlArgument.Of(margin - reach),
                WlArgument.Of(width + (2 * reach)), WlArgument.Of(height + (2 * reach)),
            ]);
        }

        Wl.Request(_surface, 5, [WlArgument.Of(region)]); // set_input_region, null for all of it
        if (region != 0)
        {
            Wl.Destroy(region);
        }

        SendBlur(margin, width, height);
    }

    // The desktop's blur behind the window, whose shape it has to be told: where a frame of our own has rounded
    // corners it would show past them, a square corner of blur over the shadow.
    private void SendBlur(int margin, int width, int height)
    {
        const int GetBackgroundEffect = 1, SetBlurRegion = 1, CreateRegion = 1;
        if (!_blurred)
        {
            if (_blur != 0)
            {
                Wl.Request(_blur, SetBlurRegion, [WlArgument.Of((nint)0)]); // none
            }

            return;
        }

        if (_blur == 0)
        {
            _blur = Wl.Create(
                WaylandConnection.BlurManager, GetBackgroundEffect, WaylandProtocols.Blur,
                [default, WlArgument.Of(_surface)]);
        }

        nint region = Wl.Create(WaylandConnection.Compositor, CreateRegion, WaylandProtocols.Region, [default]);
        if (WaylandConnection.IsKWin)
        {
            // KWin up to 6.8 measures the region from the window rather than from its surface, which starts at the
            // shadow. It keeps the blur within the window itself, so a region past every edge is right either way.
            AddRect(region, 0, 0, width + (2 * margin), height + (2 * margin));
        }
        else
        {
            AddWindowShape(region, margin, width, height);
        }

        Wl.Request(_blur, SetBlurRegion, [WlArgument.Of(region)]);
        Wl.Destroy(region);
    }

    private void AddWindowShape(nint region, int margin, int width, int height)
    {
        int top = margin > 0 ? (int)MathF.Ceiling(Style.TopCorner) : 0;
        int bottom = margin > 0 ? (int)MathF.Ceiling(Style.BottomCorner) : 0;
        for (int row = 0; row < top; row++)
        {
            int inset = CornerInset(top, row);
            AddRect(region, margin + inset, margin + row, width - (2 * inset), 1);
        }

        AddRect(region, margin, margin + top, width, height - top - bottom);
        for (int row = 0; row < bottom; row++)
        {
            int inset = CornerInset(bottom, row);
            AddRect(region, margin + inset, margin + height - 1 - row, width - (2 * inset), 1);
        }
    }

    // How far in a corner's curve is, a row's middle down from its flat edge, rounded to stay within it.
    internal static int CornerInset(int radius, int row)
    {
        float up = radius - row - 0.5f;
        return (int)MathF.Ceiling(radius - MathF.Sqrt((radius * radius) - (up * up)));
    }

    private static void AddRect(nint region, int x, int y, int width, int height)
    {
        if (width > 0 && height > 0)
        {
            Wl.Request(region, 1,
            [
                WlArgument.Of(x), WlArgument.Of(y), WlArgument.Of(width), WlArgument.Of(height),
            ]);
        }
    }

    private nint _blur;
    private bool _blurred;

    /// <inheritdoc/>
    public bool CanBlurDesktop => WaylandConnection.BlursBehind;

    /// <inheritdoc/>
    public void SetDesktopBlur(bool blurred)
    {
        lock (_frameLock)
        {
            _blurred = blurred;
            _sentWidth = 0; // sent with the next frame, which draws the window to match
        }
    }

    /// <summary>After the first frame is on screen a window opened maximized is maximized.</summary>
    public void AfterPresent()
    {
        if (_maximizeAfterFirstFrame)
        {
            _maximizeAfterFirstFrame = false;
            Wl.Request(_toplevel, 9);
            Wl.wl_display_flush(WaylandConnection.Display);
        }
    }

    // Controls of a frame of the app's own ------------------------------------------------------------------------

    public bool IsMaximized => _maximized && !_fullscreen;

    public WindowBounds RestoredBounds => _maximized || _fullscreen ? _floating : new(null, null, _width, _height);

    // The size the window had last while floating, which it goes back to.
    private WindowBounds _floating;

    public WindowBounds Bounds => new(null, null, _width, _height);

    public bool IsResizing => _resizing;

    /// <summary>Normal, maximised or full screen: a compositor never says a window is minimised.</summary>
    public WindowState State => _fullscreen ? WindowState.FullScreen
        : _maximized ? WindowState.Maximized : WindowState.Normal;

    public void SetState(WindowState state)
    {
        if (IsLayer)
        {
            return;
        }

        const uint SetMaximized = 9, UnsetMaximized = 10, SetFullscreen = 11, UnsetFullscreen = 12;
        switch (state)
        {
            case WindowState.Minimized:
                Minimize();
                break;
            case WindowState.FullScreen when !_fullscreen:
                Wl.Request(_toplevel, SetFullscreen, [WlArgument.Of(0)]); // the output the compositor picks
                break;
            case WindowState.Maximized:
                Unfullscreen();
                Wl.Request(_toplevel, SetMaximized);
                break;
            case WindowState.Normal:
                Unfullscreen();
                if (_maximized)
                {
                    Wl.Request(_toplevel, UnsetMaximized);
                }

                break;
        }

        Wl.wl_display_flush(WaylandConnection.Display);

        void Unfullscreen()
        {
            if (_fullscreen)
            {
                Wl.Request(_toplevel, UnsetFullscreen);
            }
        }
    }

    /// <summary>
    /// The window's size, logical px: taken at once while it floats (the compositor places it, so a position is
    /// ignored), else the size it goes back to.
    /// </summary>
    public void SetBounds(WindowBounds bounds)
    {
        int width = Math.Max(1, bounds.Width), height = Math.Max(1, bounds.Height);
        if (IsLayer)
        {
            SetLayerSize(width, height);
            return;
        }

        if (_maximized || _fullscreen)
        {
            _floating = new WindowBounds(null, null, width, height);
            return;
        }

        (_width, _height) = (width, height);
        _floating = new WindowBounds(null, null, width, height);
        if (!IsShown)
        {
            return; // the size the first configure is answered with
        }

        // A floating window picks its own size: the next frame is drawn at it and its geometry sent with it.
        QueueSizeChange(force: false);
    }

    /// <summary>
    /// Asks the compositor to mark the window as wanting attention: an activation request with no recent input,
    /// which a compositor takes as a request for attention rather than for the keyboard.
    /// </summary>
    public void RequestAttention()
    {
        if (!IsLayer && ActivationToken(withInput: false, DesktopAppId) is { } token)
        {
            Activate(token);
        }
    }

    public void Minimize()
    {
        if (IsLayer)
        {
            return;
        }

        Wl.Request(_toplevel, 13);
        if ((_compositorCapabilities & WindowCapabilities.Minimize) != 0)
        {
            _minimised = true;
            SetHidden(true);
        }
    }

    // Nothing drawn hidden is seen: the app draws no more until it's shown again.
    private void SetHidden(bool hidden)
    {
        if (hidden != _hidden && IsShown)
        {
            PlatformEventKind kind = hidden ? PlatformEventKind.Hidden : PlatformEventKind.Shown;
            WaylandConnection.Enqueue(new PlatformEvent { Kind = kind, WindowId = Id });
        }

        _hidden = hidden;
    }

    public void ToggleMaximize()
    {
        if (!IsLayer)
        {
            Wl.Request(_toplevel, _maximized ? 10u : 9u);
        }
    }

    public bool BeginMove()
    {
        if (IsLayer || WaylandConnection.Seat == 0 || !WaylandConnection.LeftHeld)
        {
            return false;
        }

        Wl.Request(_toplevel, 5, [WlArgument.Of(WaylandConnection.Seat), WlArgument.Of(WaylandConnection.PressSerial)]);
        return true;
    }

    /// <inheritdoc/>
    public bool CanDragOut => WaylandConnection.CanDragOut;

    /// <inheritdoc/>
    public bool BeginDragOut(DragOutData data, Action<DragOutResult> ended) =>
        WaylandConnection.BeginDragOut(_surface, data, ended);

    public bool ShowWindowMenu(float x, float y)
    {
        if (WaylandConnection.Seat == 0 || (Capabilities & WindowCapabilities.WindowMenu) == 0)
        {
            return false;
        }

        (float surfaceX, float surfaceY) = ToSurface(x, y);
        Wl.Request(_toplevel, 4,
        [
            WlArgument.Of(WaylandConnection.Seat), WlArgument.Of(WaylandConnection.InputSerial),
            WlArgument.Of((int)surfaceX), WlArgument.Of((int)surfaceY),
        ]);
        return true;
    }

    // Text, the clipboard and the cursor --------------------------------------------------------------------------

    public void StartTextInput() => WaylandConnection.SetTextInput(true);

    public void StopTextInput() => WaylandConnection.SetTextInput(false);

    public void SetTextInputArea(RectF area, float caretX) => WaylandConnection.SetTextInputArea(this, area);

    public bool SetClipboardText(ReadOnlySpan<char> text) => WaylandConnection.SetClipboard(text, []);

    public bool SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html) =>
        WaylandConnection.SetClipboard(text, html);

    public int GetClipboardText(ref char[] buffer) => WaylandConnection.GetClipboard(ref buffer, html: false);

    public int GetClipboardHtml(ref char[] buffer) => WaylandConnection.GetClipboard(ref buffer, html: true);

    public IReadOnlyList<string> GetClipboardFiles() =>
        UriList.Files(WaylandConnection.GetClipboardData(UriList.Type));

    public byte[]? GetClipboardImage() => WaylandConnection.GetClipboardData("image/png", "image/bmp", "image/jpeg");

    public bool SetClipboardImage(RgbaImage picture) => WaylandConnection.SetClipboard([], [], Png.Encode(picture));

    public void SetPrimarySelection(ReadOnlySpan<char> text) => WaylandConnection.SetPrimarySelection(text);

    public int GetPrimarySelection(ref char[] buffer) => WaylandConnection.GetPrimarySelection(ref buffer);

    public void SetCursor(PointerCursor cursor) => WaylandConnection.SetCursor(cursor);

    public void Dispose()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        lock (_frameLock)
        {
            WaylandConnection.RemoveWindow(this, _surface);
            Wl.Destroy(_iconBuffer);
            Wl.Destroy(_fractionalScale);
            Wl.Destroy(_blur);
            Wl.Destroy(_viewport);
            DestroyRole();
            Wl.Destroy(_surface);
            Wl.wl_display_flush(WaylandConnection.Display);
        }
    }

    /// <summary>
    /// The window as another client names it to put a dialog over it (an xdg-desktop-portal's parent_window):
    /// "wayland:" and the handle xdg-foreign exports it by, made the first time; "" where the compositor has no
    /// xdg-foreign. On the app's thread.
    /// </summary>
    public string PortalParent()
    {
        if (IsLayer || WaylandConnection.Exporter == 0 || _closed)
        {
            return "";
        }

        if (_exported == 0)
        {
            const int ExportToplevel = 1;
            WlArgument[] arguments = [default, WlArgument.Of(_surface)];
            _exported = Wl.Create(WaylandConnection.Exporter, ExportToplevel, WaylandProtocols.Exported, arguments);
            WaylandConnection.Listen(_exported, WaylandObject.Exported, Id);
            for (int round = 0; round < 5 && _exportedHandle == null; round++)
            {
                Wl.wl_display_roundtrip(WaylandConnection.Display);
            }
        }

        return _exportedHandle == null ? "" : "wayland:" + _exportedHandle;
    }

    private nint _exported;
    private string? _exportedHandle;

    public static bool WaitAny(out PlatformEvent platformEvent, int timeoutMs) =>
        WaylandConnection.WaitAny(out platformEvent, timeoutMs);

    public static bool PollAny(out PlatformEvent platformEvent) => WaylandConnection.PollAny(out platformEvent);

    /// <summary>Whether a compositor is there (connects on first use).</summary>
    public static bool Available => WaylandConnection.Connect();
}
