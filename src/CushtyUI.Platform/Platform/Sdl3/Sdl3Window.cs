using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.Sdl3;

/// <summary>
/// An SDL3 desktop window. Must be created, pumped and disposed on the process main thread
/// (an SDL/OS requirement). It exposes only platform-neutral types to the rest of the framework.
/// <para>SDL has one event queue for the process: <see cref="WaitAny"/>/<see cref="PollAny"/> take the next event
/// of any window, translated by the window it belongs to (its scale, its text state) and stamped with its
/// <see cref="PlatformEvent.WindowId"/>. Events of no window (quit) carry 0.</para>
/// </summary>
internal sealed unsafe class Sdl3Window : IPlatformWindow, IWindowsFrameOwner
{
    private IWebViewHost? _webViews;

    /// <inheritdoc/>
    IWebViewHost? IWindowControls.WebViews => _webViews ??= MadeWebViews();

    private static IWebViewHost MadeWebViews()
    {
        if (OperatingSystem.IsLinux())
        {
            return new LinuxWebViews(null);
        }

        if (OperatingSystem.IsMacOS())
        {
            return new NoWebViews("Web pages on macOS need CushtyUI's own window, not SDL's.");
        }

        return new NoWebViews("Web pages can't be shown on this system yet.");
    }

    private nint _metalView;
    private int _lastPixelWidth, _lastPixelHeight;
    private float _lastScale;
    private nint _waylandViewport; // SDL's wp_viewport for the window, 0 off Wayland
    private volatile float _density = 1; // pixels per window unit, written on the main thread for the render thread
    private int _lastInset;
    private readonly double _ticksPerNanosecond = Stopwatch.Frequency / 1e9;

    public string VideoDriver { get; }

    /// <summary>SDL's id for this window: <see cref="PlatformEvent.WindowId"/> of its events.</summary>
    public uint Id { get; }

    // Main thread only (SDL's rule for windows and events).
    private static readonly Dictionary<uint, Sdl3Window> OpenWindows = [];
    private static int s_initCount;
    private static uint s_wakeType;
    private static Sdl3Window? s_pending; // the window whose text event is still being handed out in pieces

    /// <summary>Windows open now.</summary>
    public static int OpenCount => OpenWindows.Count;

    /// <summary>Who draws the title bar and frame: with <see cref="WindowFrame.Custom"/>, the app.</summary>
    public WindowFrame Frame { get; }

    public Sdl3Window(
        string title, int width, int height, bool resizable = true, WindowFrame frame = WindowFrame.System)
        : this(title, new WindowBounds(null, null, width, height), resizable, frame)
    {
    }

    /// <summary>
    /// Opens a window hidden, its size and position <paramref name="placement"/> (a position is ignored on Wayland),
    /// maximized if asked, when it is then the bounds it restores to.
    /// </summary>
    public Sdl3Window(
        string title,
        WindowBounds placement,
        bool resizable = true,
        WindowFrame frame = WindowFrame.System,
        bool maximized = false,
        bool systemPlaces = false)
    {
        _ = systemPlaces; // SDL places a window it isn't given a position for itself
        int width = placement.Width;
        int height = placement.Height;
        Frame = frame;
        _resizable = resizable;
        Sdl.EnsureResolver();
        foreach ((string name, string value) in Hints)
        {
            SetHint(name, value);
        }

        if (s_initCount == 0 && Sdl.SDL_InitSubSystem(Sdl.InitVideo) == 0)
        {
            throw new InvalidOperationException("SDL_Init failed: " + Sdl.GetError());
        }

        s_initCount++;

        VideoDriver = Marshal.PtrToStringUTF8((nint)Sdl.SDL_GetCurrentVideoDriver()) ?? "?";
        ulong flags = (resizable ? Sdl.WindowResizable : 0) | Sdl.WindowHighPixelDensity | Sdl.WindowHidden;
        if (OperatingSystem.IsMacOS())
        {
            flags |= 0x20000000; // SDL_WINDOW_METAL
        }

        if (frame != WindowFrame.System)
        {
            flags |= Sdl.WindowBorderless;
        }

        // On Wayland a window maximized before its first frame is committed takes that frame, drawn at the size it
        // was opened with, as the size it wants: KWin kept it maximized at 500 by 300. So there it is maximized once
        // the first frame is on screen (AfterPresent).
        bool afterFirstFrame = maximized && VideoDriver == "wayland";
        _maximizeAfterPresent = afterFirstFrame ? MaximizeWanted : 0;
        if (maximized && !afterFirstFrame)
        {
            flags |= Sdl.WindowMaximized;
        }

        // Wayland: a frame of our own has a margin round it for its shadow, transparent, and part of the surface.
        bool shadowOff = Environment.GetEnvironmentVariable("CUSHTY_NO_SHADOW") == "1";
        if (frame == WindowFrame.Custom && VideoDriver == "wayland" && !shadowOff)
        {
            flags |= Sdl.WindowTransparent;
            _ownShadow = true;
            _margin = ShadowMargin;
        }

        int margin = (int)_margin;
        fixed (byte* titleText = Utf8(title))
        {
            Handle = Sdl.SDL_CreateWindow(titleText, width + (2 * margin), height + (2 * margin), flags);
        }

        if (Handle == 0)
        {
            if (--s_initCount == 0)
            {
                Sdl.SDL_QuitSubSystem(Sdl.InitVideo);
            }

            throw new InvalidOperationException("SDL_CreateWindow failed: " + Sdl.GetError());
        }

        Id = Sdl.SDL_GetWindowID(Handle);
        OpenWindows[Id] = this;
        // The size asked for is logical. Where window units are physical pixels (X11, Windows) the
        // pixel density is 1 even on a scaled display, so scale the window up to keep its logical size;
        // otherwise a 900x640 window at 200% gave a 450x320 layout. (Wayland and macOS report a density
        // equal to the scale and size windows in logical units already.)
        float scale = Scale, density = Sdl.SDL_GetWindowPixelDensity(Handle);
        if (scale != 1 && MathF.Abs(density - 1) < 0.01f)
        {
            Sdl.SDL_SetWindowSize(Handle, (int)MathF.Round(width * scale), (int)MathF.Round(height * scale));
        }

        bool placed = VideoDriver != "wayland" && placement.X is int left && placement.Y is int top
            && Sdl.SDL_SetWindowPosition(Handle, left, top) != 0;
        WindowBounds opened = placed ? placement : placement with { X = null, Y = null };
        _bounds = new RestoredBoundsTracker(opened);

        if (VideoDriver == "wayland")
        {
            // Our own seat and pointer, for a frame's move and a drag out (WindowMove, WaylandDragOut).
            uint properties = Sdl.SDL_GetWindowProperties(Handle);
            WindowMove.PrepareWayland(GetPointer(properties, "SDL.window.wayland.display"));
        }

        if (frame == WindowFrame.Custom)
        {
            // The edges resize the window; the title bar's drag, double click and menu are the app's (WindowMove).
            Sdl.SDL_SetWindowHitTest(Handle, &HitTest, (void*)(nint)Id);

            if (OperatingSystem.IsWindows())
            {
                // An overlapped window to the system, all of it the client area but the sizing border: DWM draws the
                // shadow.
                _hwnd = GetPointer(Sdl.SDL_GetWindowProperties(Handle), "SDL.window.win32.hwnd");
                if (_hwnd != 0)
                {
                    WindowsFrame.Apply(_hwnd, _resizable, this);
                    _edgesOutside = _resizable;
                }
            }
        }
        else if (OperatingSystem.IsWindows())
        {
            // The system's frame: our procedure is still put in front, for what is asked of every window (UI
            // Automation).
            nint hwnd = GetPointer(Sdl.SDL_GetWindowProperties(Handle), "SDL.window.win32.hwnd");
            if (hwnd != 0)
            {
                WindowsFrame.Attach(hwnd, this);
            }
        }

        if (VideoDriver == "wayland")
        {
            _waylandViewport = GetPointer(Sdl.SDL_GetWindowProperties(Handle), "SDL.window.wayland.viewport");
        }

        _density = Sdl.SDL_GetWindowPixelDensity(Handle);
        if (s_wakeType == 0)
        {
            s_wakeType = Sdl.SDL_RegisterEvents(2); // presentation changed, plain wake
        }

        _wakeType = s_wakeType;
        if (Environment.GetEnvironmentVariable("CUSHTY_BENCH_WHEEL") is { Length: > 0 } wheel)
        {
            StartBench(wheel, key: false);
        }
        else if (Environment.GetEnvironmentVariable("CUSHTY_BENCH_KEY") is { Length: > 0 } key)
        {
            StartBench(key, key: true);
        }
    }

    /// <summary>
    /// Bench aids. After <c>delay</c> seconds a thread queues input <c>hz</c> times a second for <c>seconds</c>, then
    /// asks the app to quit, so the session summary prints. The events go through SDL's queue like real ones, and the
    /// desktop's pointer and keyboard are left alone.
    /// <para>CUSHTY_BENCH_WHEEL="x,y,hz,seconds,delay[,notches]": wheel steps at window point (x, y), the direction
    /// flipping every 1.5 s.</para>
    /// <para>CUSHTY_BENCH_KEY="keycode,hz,seconds,delay": presses and releases an SDL keycode (0x40000051 is
    /// Down).</para>
    /// </summary>
    private void StartBench(string spec, bool key)
    {
        string[] parts = spec.Split(',');
        var invariant = CultureInfo.InvariantCulture;
        int at = key ? 1 : 2;
        float x = key ? 0 : float.Parse(parts[0], invariant);
        float y = key ? 0 : float.Parse(parts[1], invariant);
        float notches = !key && parts.Length > 5 ? float.Parse(parts[5], invariant) : 1;
        uint code = 0;
        if (key && parts[0].StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            code = uint.Parse(parts[0].AsSpan(2), NumberStyles.HexNumber, invariant);
        }
        else if (key)
        {
            code = uint.Parse(parts[0], invariant);
        }

        double refreshRate = double.Parse(parts[at], invariant);
        double seconds = double.Parse(parts[at + 1], invariant);
        double delay = double.Parse(parts[at + 2], invariant);
        uint id = Id;
        var thread = new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(delay));
            int count = (int)(seconds * refreshRate);
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++)
            {
                long due = start + (long)(i / refreshRate * Stopwatch.Frequency);
                while (Stopwatch.GetTimestamp() < due)
                {
                    double left = (due - Stopwatch.GetTimestamp()) / (double)Stopwatch.Frequency;
                    if (left > 0.002)
                    {
                        Thread.Sleep(1);
                    }
                    else
                    {
                        Thread.SpinWait(50);
                    }
                }

                SdlEvent sdlEvent = default;
                if (key)
                {
                    sdlEvent.Key.Type = SdlEventType.KeyDown;
                    sdlEvent.Key.Timestamp = Sdl.SDL_GetTicksNS();
                    sdlEvent.Key.WindowId = id;
                    sdlEvent.Key.Key = code;
                    sdlEvent.Key.Down = 1;
                    Sdl.SDL_PushEvent(&sdlEvent);
                    sdlEvent.Key.Type = SdlEventType.KeyUp;
                    sdlEvent.Key.Down = 0;
                }
                else
                {
                    sdlEvent.Wheel.Type = SdlEventType.MouseWheel;
                    sdlEvent.Wheel.WindowId = id;
                    sdlEvent.Wheel.Y = (int)(i / (1.5 * refreshRate)) % 2 == 0 ? -notches : notches;
                    sdlEvent.Wheel.MouseX = x;
                    sdlEvent.Wheel.MouseY = y;
                }

                sdlEvent.Timestamp = Sdl.SDL_GetTicksNS();
                Sdl.SDL_PushEvent(&sdlEvent);
            }

            Thread.Sleep(500);
            SdlEvent quit = default;
            quit.Type = SdlEventType.Quit;
            quit.Timestamp = Sdl.SDL_GetTicksNS();
            Sdl.SDL_PushEvent(&quit);
        })
        {
            IsBackground = true,
            Name = "bench input"
        };
        thread.Start();
    }

    private readonly uint _wakeType;

    /// <summary>
    /// Makes this window a child of <paramref name="parent"/> (kept above it, and closed with it by some
    /// window managers); <paramref name="modal"/> also asks the platform to block the parent's input.
    /// </summary>
    void IPlatformWindow.SetParent(IPlatformWindow? parent, bool modal) => SetParent(parent as Sdl3Window, modal);

    /// <inheritdoc cref="IPlatformWindow.SetParent"/>
    public void SetParent(Sdl3Window? parent, bool modal)
    {
        Sdl.SDL_SetWindowParent(Handle, parent?.Handle ?? 0);
        if (parent != null)
        {
            Sdl.SDL_SetWindowModal(Handle, modal ? (byte)1 : (byte)0);
        }
    }

    /// <summary>Asks the window manager to raise the window and give it focus.</summary>
    public void Raise() => Sdl.SDL_RaiseWindow(Handle);

    public void SetMinimumSize(int width, int height)
    {
        (_minW, _minH) = (width, height);
        // Until Show has the toplevel's configures (WindowMove.HookToplevel), SDL takes them as the surface's size,
        // and its minimum, the margin included, keeps the first from shrinking the window into its margin.
        int margin = _ownShadow && _toplevel == 0 ? (int)_margin : 0;
        Sdl.SDL_SetWindowMinimumSize(Handle, width + (2 * margin), height + (2 * margin));
    }

    // With a frame of our own on Wayland SDL's window is the surface, a shadow margin round the window, but SDL gives
    // xdg_toplevel its minimum as it is and the compositor reads it as the window geometry's: given the surface's,
    // 1156 for a Gallery made to go down to 1000, KWin grew the window to 1156 whenever SDL's frame callback sent it
    // again (SetMinMaxDimensions, before each ack), the edge dragged to the minimum. Once shown, the window's own.
    private int _minW, _minH;

    // A frame of our own on Wayland: the surface is the window and a margin on each side, in which the app draws the
    // window's shadow (Compositor.Inset) and the edges can be taken from a little outside the window, as with the
    // system's frames. The margin goes while the window is maximized, fullscreen or tiled. (WindowMove has the
    // protocol.) Elsewhere a frame of our own has neither yet: X11 needs _GTK_FRAME_EXTENTS. On Windows DWM draws the
    // shadow and the corners outside the window (WindowsFrame), so there is no margin of ours.
    // The sizes are the desktop's own windows' (FrameStyle.Current: KWin's Breeze decoration under Plasma, libadwaita
    // elsewhere): the margin is as far as their shadow reaches, the edges are taken from outside the window only, and
    // a corner from as far along each edge as theirs. Compositor.EmitWindowFrame draws the shadow.
    private static readonly FrameStyle CurrentStyle = FrameStyle.Current;
    private static float ShadowMargin => CurrentStyle.Margin;
    private static float ResizeOutside => CurrentStyle.ResizeOutside;
    private readonly bool _ownShadow;
    private float _margin;
    private int _frameWidth, _frameHeight, _frameMargin = -1; // the geometry last sent, under _frameLock
    private nint _toplevel;
    // Whether the render thread has presented, under _frameLock; and the margin of each surface size configured
    // lately, newest last, for it to find the margin a frame was drawn with.
    private readonly Lock _frameLock = new();
    private bool _dragging; // the compositor's last configure said its edge is being dragged, under _frameLock
    private bool _presenting;
    private readonly (int Width, int Height, int Margin)[] _configured = new (int, int, int)[8];
    private int _configuredCount;
    private int _presentedW, _presentedH; // logical size of the last frame presented, under _frameLock

    // KWin moves a window by the gravity of the configure acked before a commit, and when a commit changes the window's
    // size with none acked, by its own: from the centre. While the edge is dragged the geometry goes with the frame
    // drawn for it (BeforePresent), and with the GPU busy a frame drawn for the size before took SDL's ack with it,
    // its size unchanged, and the next frame, the new size, went with none: the right edge dragged to the minimum,
    // 1020 to 1000, and KWin moved the window 10 px right (KWin 6.8, XdgToplevelWindow::handleRoleCommit,
    // preferredSpontaneousGravity). So under KWin a commit changing the size during a drag acks the configure of the
    // size its frame was drawn for, the first of that size not acked yet. Not simply the newest: acked with a frame
    // drawn for an older size, it went with that frame, and the frame of its own size after it had none, 30 px in a
    // fast drag. SDL acks too, the newest, and KWin goes by the last ack before a commit, so one of SDL's is followed
    // by our last again: a frame of the size before, drawn once more, then uses up none of the ones still to come.
    // Without that 7 fast drags in 40 moved the window, by up to 80 px. KWin takes an ack it has had as no ack
    // (wlroots would not: it's an error there).
    internal nint XdgSurface { get; private set; }
    private readonly (uint Serial, int Width, int Height)[] _serials = new (uint, int, int)[32];
    private int _serialCount;
    private int _configureWidth, _configureHeight; // the surface size of the toplevel configure before its serial
    private uint _ackedSerial; // the last configure we acked; with the above, under _frameLock

    internal void OnSurfaceConfigure(uint serial)
    {
        lock (_frameLock)
        {
            _serials[_serialCount++ % _serials.Length] = (serial, _configureWidth, _configureHeight);
            if (!_dragging)
            {
                _ackedSerial = serial; // SDL's ack of it is the one that counts
            }
        }
    }

    // Under _frameLock: acks the configure this frame was drawn for. One of no size that was asked for, or whose
    // configure has gone with another, takes the next there is.
    private void AckConfigureOfSize(int width, int height)
    {
        uint next = 0;
        for (int i = Math.Max(0, _serialCount - _serials.Length); i < _serialCount; i++)
        {
            (uint serial, int configuredWidth, int configuredHeight) = _serials[i % _serials.Length];
            if (serial <= _ackedSerial)
            {
                continue;
            }

            if (configuredWidth == width && configuredHeight == height)
            {
                next = serial;
                break;
            }

            if (next == 0)
            {
                next = serial;
            }
        }

        if (next != 0)
        {
            _ackedSerial = next;
        }

        AckAgain();
    }

    // Under _frameLock: our last ack, after one of SDL's.
    private void AckAgain()
    {
        if (_ackedSerial != 0)
        {
            WindowMove.AckConfigure(XdgSurface, _ackedSerial);
        }
    }

    /// <summary>
    /// Physical px of transparent margin round the window on each side, where the app draws its shadow (0 when the
    /// system draws the frame, or the window is maximized). <see cref="PixelSize"/> and pointer positions are the
    /// window's, inside it.
    /// </summary>
    public int Inset => (int)MathF.Round(_margin * Scale);

    // The margin in logical px as the app's coordinates use it (the inset, rounded to whole pixels, over the scale).
    private float Offset => _margin == 0 ? 0 : Inset / Scale;

    /// <summary>
    /// A configure from the compositor, before SDL takes it: its size is the window's, SDL's is the surface's.
    /// </summary>
    internal void OnConfigure(ref int width, ref int height, bool floating, bool resizing)
    {
        _margin = floating ? ShadowMargin : 0;
        lock (_frameLock)
        {
            _dragging = resizing;
            (_configureWidth, _configureHeight) = (0, 0);
        }

        if (width <= 0 || height <= 0)
        {
            return; // SDL keeps its size, the surface's
        }

        int margin = (int)_margin;
        width += 2 * margin;
        height += 2 * margin;
        lock (_frameLock)
        {
            (_configureWidth, _configureHeight) = (width, height);
        }

        UpdateFrame(width, height);
    }

    private void UpdateFrame()
    {
        if (!_ownShadow)
        {
            return;
        }

        int width, height;
        Sdl.SDL_GetWindowSize(Handle, &width, &height);
        UpdateFrame(width, height);
    }

    // While the edge is dragged the geometry goes with the frame drawn for it. Sent here as each configure came, the
    // next commit, a frame drawn for the old size, carried the new one, and KWin moved the window sideways for a
    // frame, 78, 52 and 12 px in one fast drag of the right edge. So during a drag the render thread sends it
    // (BeforePresent) and this keeps each size's margin for it. Otherwise it goes here, as the configure comes:
    // an older frame's size committed then is taken by KWin as the size the window wants, which at startup left the
    // Gallery at its own default size rather than the one the compositor gave it.
    private void UpdateFrame(int width, int height)
    {
        int margin = (int)_margin;
        if (!_ownShadow)
        {
            return;
        }

        lock (_frameLock)
        {
            bool sameAsLast = _configuredCount != 0
                && _configured[(_configuredCount - 1) % _configured.Length] == (width, height, margin);
            if (!sameAsLast)
            {
                _configured[_configuredCount++ % _configured.Length] = (width, height, margin);
            }

            if (!_presenting || !_dragging)
            {
                SendFrame(width, height, margin);
            }
        }
    }

    // Under _frameLock, on either thread (requests on a Wayland proxy are thread safe).
    private void SendFrame(int width, int height, int margin)
    {
        if (width == _frameWidth && height == _frameHeight && margin == _frameMargin)
        {
            return;
        }

        (_frameWidth, _frameHeight, _frameMargin) = (width, height, margin);
        uint properties = Sdl.SDL_GetWindowProperties(Handle);
        WindowMove.SetFrame(
            GetPointer(properties, "SDL.window.wayland.xdg_surface"),
            GetPointer(properties, "SDL.window.wayland.surface"),
            margin, margin, Math.Max(1, width - (2 * margin)), Math.Max(1, height - (2 * margin)),
            (int)ResizeOutside);
    }

    /// <summary>
    /// Called by the render thread just before it presents a frame of this many pixels (the surface's). On Wayland
    /// the commit that carries the frame carries what was drawn: the window's geometry in it, with the margin of the
    /// configure it was drawn for, and the viewport at its size rather than the size SDL last acked
    /// (<see cref="WaylandViewport"/>). A frame is shown where and as it was drawn, from the top-left.
    /// </summary>
    public void BeforePresent(int pixelWidth, int pixelHeight)
    {
        if (_waylandViewport == 0)
        {
            return;
        }

        (int width, int height) = WaylandViewport.Logical(pixelWidth, pixelHeight, _density);
        lock (_frameLock)
        {
            (_presentedW, _presentedH) = (width, height);
            WaylandViewport.Set(_waylandViewport, width, height);
            if (!_ownShadow || _toplevel == 0 || !_dragging)
            {
                return;
            }

            _presenting = true;
            int margin = _frameMargin < 0 ? (int)_margin : _frameMargin;
            for (int i = _configuredCount - 1; i >= 0 && i >= _configuredCount - _configured.Length; i--)
            {
                (int configuredWidth, int configuredHeight, int configuredMargin) = _configured[i % _configured.Length];
                if (configuredWidth == width && configuredHeight == height)
                {
                    margin = configuredMargin;
                    break;
                }
            }

            bool resized = width != _frameWidth || height != _frameHeight || margin != _frameMargin;
            if (WindowMove.IsKWin && XdgSurface != 0)
            {
                if (resized)
                {
                    AckConfigureOfSize(width, height);
                }
                else
                {
                    AckAgain();
                }
            }

            SendFrame(width, height, margin);
        }
    }

    // SDL has just set the viewport to the window's new size, and acked its configure. A frame the render thread
    // presented before that may not be committed yet (Mesa commits from a thread of its own once the GPU is done,
    // 50 ms later on lavapipe): set both back to that frame's, which the next frame's own BeforePresent replaces.
    private void ReassertPresented()
    {
        if (_waylandViewport == 0)
        {
            return;
        }

        lock (_frameLock)
        {
            if (_presentedW > 0)
            {
                WaylandViewport.Set(_waylandViewport, _presentedW, _presentedH);
            }

            if (_dragging && _ownShadow && WindowMove.IsKWin && XdgSurface != 0)
            {
                AckAgain(); // SDL has acked too
            }
        }
    }

    private readonly bool _resizable;
    // The left, right and bottom edges resize from the system's border outside the window (Windows, WindowsFrame),
    // so only the top resizes from inside.
    private readonly bool _edgesOutside;

    /// <summary>How far in from the edge of a window without a system frame a press resizes it, logical px.</summary>
    public const float ResizeBorder = 6;
    // A press this far along an edge from a corner resizes from the corner.
    private const float ResizeCorner = 16;

    /// <inheritdoc cref="WindowHooks.ModalPump"/>
    public static Action<uint>? ModalPump
    {
        get => WindowHooks.ModalPump;
        set => WindowHooks.ModalPump = value;
    }

    /// <inheritdoc cref="WindowHooks.ModalSizing"/>
    public static Action<uint, int, int>? ModalSizing
    {
        get => WindowHooks.ModalSizing;
        set => WindowHooks.ModalSizing = value;
    }

    void IWindowsFrameOwner.PumpSizing(int width, int height) => WindowHooks.ModalSizing?.Invoke(Id, width, height);

    /// <summary>
    /// Windows, from inside <see cref="ModalSizing"/>: moves the window to the size it was called with now, as its
    /// frame of that size is about to be presented (<see cref="WindowsFrame.MoveToSizing"/>).
    /// </summary>
    public static void MoveToSizing(uint id)
    {
        if (OperatingSystem.IsWindows() && OpenWindows.TryGetValue(id, out Sdl3Window? window))
        {
            WindowsFrame.MoveToSizing(window.NativeHandle);
        }
    }

    void IWindowsFrameOwner.PumpModal() => WindowHooks.ModalPump?.Invoke(Id);

    // Windows: the handle of a window with a frame of our own, which Windows' own commands then drive (WindowsFrame).
    private readonly nint _hwnd;

    /// <summary>The window's native handle on Windows (any frame), 0 elsewhere.</summary>
    public nint NativeHandle => OperatingSystem.IsWindows()
        ? GetPointer(Sdl.SDL_GetWindowProperties(Handle), "SDL.window.win32.hwnd")
        : 0;

    /// <inheritdoc cref="WindowHooks.GetObject"/>
    public static WindowHooks.GetObjectHandler? GetObject
    {
        get => WindowHooks.GetObject;
        set => WindowHooks.GetObject = value;
    }

    public bool IsMaximized => _hwnd != 0 && OperatingSystem.IsWindows()
        ? WindowsFrame.IsMaximized(_hwnd)
        : (Sdl.SDL_GetWindowFlags(Handle) & Sdl.WindowMaximized) != 0;

    public WindowBounds RestoredBounds => IsRestored ? CurrentBounds() : _bounds.Restored;

    private readonly RestoredBoundsTracker _bounds;

    // A window opened maximized on Wayland: wanted until its first frame is presented, then asked of the main thread.
    private const int MaximizeWanted = 1;
    private const int MaximizeAsked = 2;
    private int _maximizeAfterPresent;

    /// <summary>
    /// Called on the render thread once a frame has been presented: a Wayland window opened maximized is maximized
    /// now, on the main thread, as its first frame is on screen.
    /// </summary>
    public void AfterPresent()
    {
        if (Volatile.Read(ref _maximizeAfterPresent) != MaximizeWanted)
        {
            return;
        }

        Volatile.Write(ref _maximizeAfterPresent, MaximizeAsked);
        WakePlain(); // SDL_PushEvent is thread-safe
    }

    private bool IsRestored => !IsMaximized
        && (Sdl.SDL_GetWindowFlags(Handle) & (Sdl.WindowMinimized | Sdl.WindowFullscreen)) == 0;

    // The bounds a window is opened with: its size in logical px without the margin of a frame of our own, and its
    // position where the platform says.
    private WindowBounds CurrentBounds()
    {
        int width, height;
        Sdl.SDL_GetWindowSize(Handle, &width, &height);
        int margin = (int)_margin;
        width -= 2 * margin;
        height -= 2 * margin;
        float scale = Scale;
        if (scale != 1 && MathF.Abs(Sdl.SDL_GetWindowPixelDensity(Handle) - 1) < 0.01f)
        {
            width = (int)MathF.Round(width / scale);
            height = (int)MathF.Round(height / scale);
        }

        if (VideoDriver == "wayland")
        {
            return new WindowBounds(null, null, width, height);
        }

        (int x, int y) = Position;
        return new WindowBounds(x, y, width, height);
    }

    // Keeps the bounds the window restores to from its moves and resizes (RestoredBoundsTracker).
    private void TrackBounds(in SdlEvent sdlEvent)
    {
        switch (sdlEvent.Type)
        {
            case SdlEventType.WindowMoved:
            case SdlEventType.WindowResized:
                if (IsRestored)
                {
                    _bounds.Record(CurrentBounds(), sdlEvent.Timestamp);
                }

                break;
            case SdlEventType.WindowMaximized:
            case SdlEventType.WindowMinimized:
            case SdlEventType.WindowEnterFullscreen:
                _bounds.LeftRestored(sdlEvent.Timestamp);
                break;
        }
    }

    public void Minimize()
    {
        if (_hwnd != 0 && OperatingSystem.IsWindows())
        {
            WindowsFrame.Minimize(_hwnd);
        }
        else
        {
            Sdl.SDL_MinimizeWindow(Handle);
        }
    }

    public void ToggleMaximize()
    {
        if (_hwnd != 0 && OperatingSystem.IsWindows())
        {
            WindowsFrame.ToggleMaximize(_hwnd);
        }
        else if (IsMaximized)
        {
            Sdl.SDL_RestoreWindow(Handle);
        }
        else
        {
            Sdl.SDL_MaximizeWindow(Handle);
        }
    }

    public bool BeginMove()
    {
        if (_hwnd != 0 && OperatingSystem.IsWindows())
        {
            return WindowsFrame.BeginMove(_hwnd);
        }

        uint properties = Sdl.SDL_GetWindowProperties(Handle);
        if (VideoDriver == "wayland")
        {
            return WindowMove.WaylandMove(GetPointer(properties, "SDL.window.wayland.xdg_toplevel"));
        }

        if (VideoDriver == "x11")
        {
            float x, y;
            Sdl.SDL_GetGlobalMouseState(&x, &y);
            long xWindow;
            fixed (byte* nameText = Utf8("SDL.window.x11.window"))
            {
                xWindow = Sdl.SDL_GetNumberProperty(properties, nameText, 0);
            }

            return WindowMove.X11Move(GetPointer(properties, "SDL.window.x11.display"), (nint)xWindow, (int)x, (int)y);
        }

        return false; // macOS: not done yet
    }

    /// <inheritdoc/>
    public WindowState State
    {
        get
        {
            ulong flags = Sdl.SDL_GetWindowFlags(Handle);
            if ((flags & Sdl.WindowMinimized) != 0)
            {
                return WindowState.Minimized;
            }

            if ((flags & Sdl.WindowFullscreen) != 0)
            {
                return WindowState.FullScreen;
            }

            return IsMaximized ? WindowState.Maximized : WindowState.Normal;
        }
    }

    /// <inheritdoc/>
    public void SetState(WindowState state)
    {
        WindowState now = State;
        WindowBounds restored = now == WindowState.FullScreen ? _beforeFullScreen : RestoredBounds;
        if (now == WindowState.FullScreen && state != WindowState.FullScreen)
        {
            Sdl.SDL_SetWindowFullscreen(Handle, 0);
            now = State; // back to what it was before, maximised perhaps
        }

        switch (state)
        {
            case WindowState.Minimized:
                Minimize();
                break;
            case WindowState.Maximized when !IsMaximized:
                ToggleMaximize();
                break;
            case WindowState.Normal when now != WindowState.Normal: // from full screen, SDL may yet go back maximised
                Sdl.SDL_RestoreWindow(Handle);
                if (now == WindowState.Minimized && IsMaximized)
                {
                    Sdl.SDL_RestoreWindow(Handle); // it was maximised before it was minimised
                }

                break;
            case WindowState.FullScreen when now != WindowState.FullScreen:
                _beforeFullScreen = restored;
                Sdl.SDL_SetWindowFullscreen(Handle, 1);
                break;
        }

        if (state == WindowState.Normal && _hwnd != 0 && State == WindowState.Normal)
        {
            SetBounds(restored); // SDL's own idea of the size it restores to leaves out a custom frame's border
        }
    }

    private WindowBounds _beforeFullScreen;

    /// <inheritdoc/>
    public WindowBounds Bounds => CurrentBounds();

    /// <inheritdoc/>
    public void SetBounds(WindowBounds bounds)
    {
        if (!IsRestored)
        {
            return; // SDL has no bounds to restore to that can be set
        }

        int margin = (int)_margin;
        int width = bounds.Width + (2 * margin), height = bounds.Height + (2 * margin);
        float scale = Scale;
        bool inPixels = scale != 1 && MathF.Abs(Sdl.SDL_GetWindowPixelDensity(Handle) - 1) < 0.01f;
        if (inPixels)
        {
            (width, height) = ((int)MathF.Round(width * scale), (int)MathF.Round(height * scale));
        }

        // A frame of the app's own on Windows keeps the system's sizing border round its client area, which SDL
        // counts as the client's: the size asked for is the border's too, and the window starts that far left.
        (int side, int bottom) = _hwnd != 0 && OperatingSystem.IsWindows() ? WindowsFrame.Border(_hwnd) : (0, 0);
        float unit = inPixels ? 1 : scale;
        width += (int)MathF.Round(2 * side / unit);
        height += (int)MathF.Round(bottom / unit);
        Sdl.SDL_SetWindowSize(Handle, width, height);
        if (VideoDriver != "wayland" && bounds.X is int x && bounds.Y is int y)
        {
            Sdl.SDL_SetWindowPosition(Handle, x - (int)MathF.Round(side / unit), y);
        }
    }

    /// <inheritdoc/>
    public bool TopMost => (Sdl.SDL_GetWindowFlags(Handle) & Sdl.WindowAlwaysOnTop) != 0;

    /// <inheritdoc/>
    public void SetTopMost(bool topMost) => Sdl.SDL_SetWindowAlwaysOnTop(Handle, topMost ? (byte)1 : (byte)0);

    /// <inheritdoc/>
    public void SetMaximumSize(int width, int height) => Sdl.SDL_SetWindowMaximumSize(Handle, width, height);

    /// <inheritdoc/>
    public void RequestAttention()
    {
        const int UntilFocused = 2; // SDL_FLASH_UNTIL_FOCUSED
        Sdl.SDL_FlashWindow(Handle, UntilFocused);
    }

    /// <summary>
    /// What the window can do: not resized from an edge the app draws (SDL hands no resize over), not placed on
    /// Wayland, and what the compositor allows there.
    /// </summary>
    public WindowCapabilities Capabilities
    {
        get
        {
            WindowCapabilities capabilities = _capabilities & ~WindowCapabilities.Resize;
            if (VideoDriver == "wayland")
            {
                capabilities &= ~(WindowCapabilities.Position | WindowCapabilities.TopMost);
            }

            return capabilities;
        }
        private set => _capabilities = value;
    }

    private WindowCapabilities _capabilities = WindowCapabilities.All;

    /// <summary>The compositor changed what the window may do: the app hears it at the next event.</summary>
    internal void OnCapabilities(WindowCapabilities capabilities)
    {
        if (capabilities != _capabilities)
        {
            Capabilities = capabilities;
            WakePlain();
        }
    }

    /// <inheritdoc/>
    public bool CanDragOut => VideoDriver switch
    {
        "wayland" => WaylandDragOut.Available,
        "x11" => X11DragOut.Available,
        _ => false, // Windows and macOS: not done yet
    };

    /// <inheritdoc/>
    public bool BeginDragOut(DragOutData data, Action<DragOutResult> ended)
    {
        if (VideoDriver == "wayland")
        {
            nint surface = GetPointer(Sdl.SDL_GetWindowProperties(Handle), "SDL.window.wayland.surface");
            return WaylandDragOut.Begin(surface, data, ended);
        }

        if (VideoDriver == "x11")
        {
            uint properties = Sdl.SDL_GetWindowProperties(Handle);
            long xWindow;
            fixed (byte* nameText = Utf8("SDL.window.x11.window"))
            {
                xWindow = Sdl.SDL_GetNumberProperty(properties, nameText, 0);
            }

            nint display = GetPointer(properties, "SDL.window.x11.display");
            return X11DragOut.Begin(display, (nint)xWindow, data, ended);
        }

        return false; // Windows and macOS: not done yet
    }

    /// <inheritdoc/>
    public void SetMaximizeButton(RectF rect)
    {
        if (_hwnd == 0 || !OperatingSystem.IsWindows())
        {
            return;
        }

        float scale = WindowUnitsPerLogical;
        WindowsFrame.SetMaximizeButton(_hwnd, (int)MathF.Floor(rect.X * scale), (int)MathF.Floor(rect.Y * scale),
            (int)MathF.Ceiling(rect.Width * scale), (int)MathF.Ceiling(rect.Height * scale));
    }

    // Windows: the pointer is over the maximise button as the system's non-client area, which SDL isn't told of. These
    // tell the app, as SDL's own pointer events do (window pixels).
    void IWindowsFrameOwner.PointerMove(int x, int y)
    {
        SdlEvent sdlEvent = default;
        sdlEvent.Motion.Type = SdlEventType.MouseMotion;
        sdlEvent.Motion.Timestamp = Sdl.SDL_GetTicksNS();
        sdlEvent.Motion.WindowId = Id;
        sdlEvent.Motion.X = x;
        sdlEvent.Motion.Y = y;
        Sdl.SDL_PushEvent(&sdlEvent);
    }

    void IWindowsFrameOwner.PointerButton(int x, int y, bool down)
    {
        SdlEvent sdlEvent = default;
        sdlEvent.Button.Type = down ? SdlEventType.MouseButtonDown : SdlEventType.MouseButtonUp;
        sdlEvent.Button.Timestamp = Sdl.SDL_GetTicksNS();
        sdlEvent.Button.WindowId = Id;
        sdlEvent.Button.Button = 1;
        sdlEvent.Button.Down = down ? (byte)1 : (byte)0;
        sdlEvent.Button.Clicks = 1;
        sdlEvent.Button.X = x;
        sdlEvent.Button.Y = y;
        Sdl.SDL_PushEvent(&sdlEvent);
    }

    void IWindowsFrameOwner.PointerLeft()
    {
        SdlEvent sdlEvent = default;
        sdlEvent.Type = SdlEventType.WindowMouseLeave;
        sdlEvent.Timestamp = Sdl.SDL_GetTicksNS();
        sdlEvent.WindowId = Id;
        Sdl.SDL_PushEvent(&sdlEvent);
    }

    /// <summary>Native file dialogs over this window, through SDL.</summary>
    public IFileDialogHost FileDialogs => _fileDialogs ??= new SdlFileDialogs(this);

    private SdlFileDialogs? _fileDialogs;

    public bool ShowWindowMenu(float x, float y)
    {
        float toWindow = WindowUnitsPerLogical;
        int windowX = (int)((x + Offset) * toWindow);
        int windowY = (int)((y + Offset) * toWindow);
        return Sdl.SDL_ShowWindowSystemMenu(Handle, windowX, windowY) != 0;
    }

    // Window units (what SDL's hit test and system menu take) per logical px: 1 where windows are sized in logical
    // units (Wayland, macOS), the scale where they are in pixels (X11, Windows).
    private float WindowUnitsPerLogical => MathF.Abs(Sdl.SDL_GetWindowPixelDensity(Handle) - 1) < 0.01f ? Scale : 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static int HitTest(nint window, SdlPoint* point, void* data)
    {
        const int Normal = 0;
        const int TopLeft = 2;
        const int Top = 3;
        const int TopRight = 4;
        const int Right = 5;
        const int BottomRight = 6;
        const int Bottom = 7;
        const int BottomLeft = 8;
        const int Left = 9;
        if (!OpenWindows.TryGetValue((uint)(nint)data, out Sdl3Window? self) || !self._resizable)
        {
            return Normal;
        }

        if ((Sdl.SDL_GetWindowFlags(window) & (Sdl.WindowMaximized | Sdl.WindowFullscreen)) != 0)
        {
            return Normal;
        }

        int width, height;
        Sdl.SDL_GetWindowSize(window, &width, &height);
        float unit = self.WindowUnitsPerLogical;
        float border = ResizeBorder * unit;
        float corner = ResizeCorner * unit;
        float x = point->X;
        float y = point->Y;
        if (self._margin > 0)
        {
            FrameEdge edge = CurrentStyle.EdgeAt(
                (x / unit) - self.Offset, (y / unit) - self.Offset,
                (width / unit) - (2 * self.Offset), (height / unit) - (2 * self.Offset));
            return edge switch
            {
                FrameEdge.TopLeft => TopLeft,
                FrameEdge.Top => Top,
                FrameEdge.TopRight => TopRight,
                FrameEdge.Right => Right,
                FrameEdge.BottomRight => BottomRight,
                FrameEdge.Bottom => Bottom,
                FrameEdge.BottomLeft => BottomLeft,
                FrameEdge.Left => Left,
                _ => Normal,
            };
        }

        if (self._edgesOutside)
        {
            if (y >= border)
            {
                return Normal;
            }

            if (x < corner)
            {
                return TopLeft;
            }

            return x >= width - corner ? TopRight : Top;
        }

        bool left = x < border;
        bool right = x >= width - border;
        bool top = y < border;
        bool bottom = y >= height - border;
        bool nearLeft = x < corner;
        bool nearRight = x >= width - corner;
        bool nearTop = y < corner;
        bool nearBottom = y >= height - corner;
        if ((top && nearLeft) || (left && nearTop))
        {
            return TopLeft;
        }

        if ((top && nearRight) || (right && nearTop))
        {
            return TopRight;
        }

        if ((bottom && nearLeft) || (left && nearBottom))
        {
            return BottomLeft;
        }

        if ((bottom && nearRight) || (right && nearBottom))
        {
            return BottomRight;
        }

        if (top)
        {
            return Top;
        }

        if (bottom)
        {
            return Bottom;
        }

        if (left)
        {
            return Left;
        }

        return right ? Right : Normal;
    }

    internal nint Handle { get; private set; }

    /// <summary>
    /// Thread-safe: queues a <see cref="PlatformEventKind.PresentationChanged"/> event, waking
    /// <see cref="WaitEvent"/>. Used by the render thread; allocation-free.
    /// </summary>
    public void Wake()
    {
        if (_wakeType == 0)
        {
            return;
        }

        SdlEvent sdlEvent = default;
        sdlEvent.Type = _wakeType;
        sdlEvent.Timestamp = Sdl.SDL_GetTicksNS();
        sdlEvent.WindowId = Id;
        Sdl.SDL_PushEvent(&sdlEvent);
    }

    /// <summary>
    /// Thread-safe: queues a <see cref="PlatformEventKind.Wake"/> event, waking <see cref="WaitEvent"/>
    /// with nothing else to do. Allocation-free.
    /// </summary>
    public void WakePlain()
    {
        if (_wakeType == 0)
        {
            return;
        }

        SdlEvent sdlEvent = default;
        sdlEvent.Type = _wakeType + 1;
        sdlEvent.Timestamp = Sdl.SDL_GetTicksNS();
        sdlEvent.WindowId = Id;
        Sdl.SDL_PushEvent(&sdlEvent);
    }

    /// <summary>
    /// The window's top-left in screen coordinates (0, 0 where the platform doesn't say, as on Wayland).
    /// </summary>
    public (int X, int Y) Position
    {
        get
        {
            int x = 0, y = 0;
            Sdl.SDL_GetWindowPosition(Handle, &x, &y);
            return (x, y);
        }
    }

    public static int SdlVersion
    {
        get
        {
            Sdl.EnsureResolver();
            return Sdl.SDL_GetVersion();
        }
    }

    /// <summary>
    /// Whether the window may be drawn to only once it's shown. On Wayland a frame committed after SDL has made its
    /// toplevel and before the compositor has configured it is a protocol error, which ends the app's connection.
    /// Elsewhere a frame drawn before has the window come up with its page in it.
    /// </summary>
    public bool DrawsOnlyOnceShown => VideoDriver == "wayland";

    /// <summary>
    /// Whether the window is on screen: as <see cref="Show"/> returns, or later for one whose parent isn't shown yet,
    /// which SDL shows after it.
    /// </summary>
    public bool IsShown { get; private set; }

    public void Show()
    {
        Sdl.SDL_ShowWindow(Handle);
        NoteShown();
    }

    // SDL says a window is shown when it has only put it off until its parent is, so on Wayland this asks for the
    // surface SDL makes as it shows one. SDL has taken that surface's first configure whenever it returns to us.
    private void NoteShown()
    {
        uint properties = Sdl.SDL_GetWindowProperties(Handle);
        if (IsShown || (DrawsOnlyOnceShown && GetPointer(properties, "SDL.window.wayland.xdg_surface") == 0))
        {
            return;
        }

        IsShown = true;
        HookFrame();
    }

    private void HookFrame()
    {
        if (!_ownShadow || _toplevel != 0)
        {
            return;
        }

        // SDL makes the xdg_toplevel when the window is first shown, and has taken its first configure by now.
        uint properties = Sdl.SDL_GetWindowProperties(Handle);
        nint toplevel = GetPointer(properties, "SDL.window.wayland.xdg_toplevel");
        if (GetPointer(properties, "SDL.window.wayland.libdecor_frame") == 0 && WindowMove.HookToplevel(toplevel, this))
        {
            _toplevel = toplevel;
            nint xdgSurface = GetPointer(properties, "SDL.window.wayland.xdg_surface");
            nint surface = GetPointer(properties, "SDL.window.wayland.surface");
            Capabilities = WindowMove.SdlCapabilities(Handle, surface, xdgSurface, toplevel) ?? WindowCapabilities.All;
            if (WindowMove.HookSurface(xdgSurface, this))
            {
                XdgSurface = xdgSurface;
            }

            if ((Sdl.SDL_GetWindowFlags(Handle) & (Sdl.WindowMaximized | Sdl.WindowFullscreen)) != 0)
            {
                _margin = 0;
            }

            UpdateFrame();
            if (_minW > 0)
            {
                SetMinimumSize(_minW, _minH);
            }

            return;
        }

        // Not SDL's own xdg_toplevel, or a libwayland we don't know: no margin, no shadow.
        Console.Error.WriteLine("[cushtyui] the window's own frame has no shadow here (its configures can't be read)");
        int width, height, margin = (int)_margin;
        Sdl.SDL_GetWindowSize(Handle, &width, &height);
        _margin = 0;
        if (_minW > 0)
        {
            SetMinimumSize(_minW, _minH);
        }

        Sdl.SDL_SetWindowSize(Handle, width - (2 * margin), height - (2 * margin));
    }

    public void SetTitle(string title)
    {
        fixed (byte* titleText = Utf8(title))
        {
            Sdl.SDL_SetWindowTitle(Handle, titleText);
        }
    }

    // SDL_PROP_APP_METADATA_IDENTIFIER_STRING, which SDL_APP_ID overrides.
    private const string AppIdentifier = "SDL.app.metadata.identifier";
    private const uint IconPixelFormat = 0x16762004; // SDL_PIXELFORMAT_ABGR8888: bytes R, G, B, A on little-endian

    /// <summary>
    /// The app's identifier for the desktop, as "org.example.Viewer": on Wayland each window's app_id and on X11
    /// its WM_CLASS, which the desktop matches to the app's .desktop file for its name and icon in the task bar and
    /// groups its windows by. Read as each window opens, so set it before the first; null for SDL's default, the
    /// executable's name. An SDL_APP_ID in the environment wins.
    /// </summary>
    public static string? AppId
    {
        get
        {
            Sdl.EnsureResolver();
            fixed (byte* name = Utf8(AppIdentifier))
            {
                return Marshal.PtrToStringUTF8((nint)Sdl.SDL_GetAppMetadataProperty(name));
            }
        }

        set
        {
            Sdl.EnsureResolver();
            fixed (byte* name = Utf8(AppIdentifier))
            {
                if (value == null)
                {
                    Sdl.SDL_SetAppMetadataProperty(name, null);
                    return;
                }

                fixed (byte* id = Utf8(value))
                {
                    Sdl.SDL_SetAppMetadataProperty(name, id);
                }
            }
        }
    }

    /// <summary>
    /// The window's icon, <paramref name="width"/> × <paramref name="height"/> straight-alpha RGBA, rows top to
    /// bottom, which SDL copies: in the title bar, the task bar and the window switcher. One image, as SDL's X11 and
    /// Windows backends take only the first and its Wayland backend adds only larger ones, which the desktop scales
    /// down. On Wayland the compositor needs xdg-toplevel-icon (KWin has it; where it's missing the icon of the
    /// .desktop file named by <see cref="AppId"/> is shown): false where it can't be set.
    /// </summary>
    public bool SetIcon(int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (width <= 0 || height <= 0 || rgba.Length < width * height * 4)
        {
            return false;
        }

        fixed (byte* pixels = rgba)
        {
            SdlSurface* surface = Sdl.SDL_CreateSurfaceFrom(width, height, IconPixelFormat, pixels, width * 4);
            if (surface == null)
            {
                return false;
            }

            bool set = Sdl.SDL_SetWindowIcon(Handle, surface) != 0;
            Sdl.SDL_DestroySurface(surface);
            return set;
        }
    }

    /// <summary>The OS's light or dark preference (Unknown where it reports none).</summary>
    public static SystemTheme SystemTheme => Sdl.SDL_GetSystemTheme() switch
    {
        1 => SystemTheme.Light,
        2 => SystemTheme.Dark,
        _ => SystemTheme.Unknown,
    };

    /// <summary>Physical pixels per logical pixel (includes the user's display scaling setting).</summary>
    public float Scale
    {
        get
        {
            float scale = Sdl.SDL_GetWindowDisplayScale(Handle);
            return scale > 0 ? scale : 1;
        }
    }

    public (int Width, int Height) PixelSize
    {
        get
        {
            int width, height, inset = Inset;
            Sdl.SDL_GetWindowSizeInPixels(Handle, &width, &height);
            return (Math.Max(0, width - (2 * inset)), Math.Max(0, height - (2 * inset)));
        }
    }

    /// <summary>
    /// SDL's id of the display the window is on (on Wayland, the primary one's until the window is shown on one).
    /// </summary>
    public uint DisplayId => Sdl.SDL_GetDisplayForWindow(Handle);

    /// <summary>
    /// Name of the display the window is on (on Wayland, the primary one until the window is shown on one).
    /// </summary>
    public string DisplayName
        => Marshal.PtrToStringUTF8((nint)Sdl.SDL_GetDisplayName(Sdl.SDL_GetDisplayForWindow(Handle))) ?? "?";

    /// <summary>
    /// Refresh rate of the display the window is on, or 0 if unknown (on Wayland, the primary display's until the
    /// window is shown on one).
    /// </summary>
    public float RefreshRate
    {
        get
        {
            SdlDisplayMode* mode = Sdl.SDL_GetCurrentDisplayMode(Sdl.SDL_GetDisplayForWindow(Handle));
            return mode == null ? 0 : mode->RefreshRate;
        }
    }

    /// <summary>Returns the OS handles needed to create a GPU surface. Call on the main thread.</summary>
    public NativeSurface GetNativeSurface() => FindSurface() with { SdlWindow = Handle };

    private NativeSurface FindSurface()
    {
        uint properties = Sdl.SDL_GetWindowProperties(Handle);
        if (OperatingSystem.IsWindows())
        {
            return new NativeSurface(NativeSurfaceKind.Win32,
                GetPointer(properties, "SDL.window.win32.instance"),
                GetPointer(properties, "SDL.window.win32.hwnd"));
        }

        if (OperatingSystem.IsMacOS())
        {
            if (_metalView == 0)
            {
                _metalView = Sdl.SDL_Metal_CreateView(Handle);
            }

            return new NativeSurface(NativeSurfaceKind.MetalLayer, 0, Sdl.SDL_Metal_GetLayer(_metalView));
        }

        nint waylandDisplay = GetPointer(properties, "SDL.window.wayland.display");
        nint waylandSurface = GetPointer(properties, "SDL.window.wayland.surface");
        if (waylandDisplay != 0 && waylandSurface != 0)
        {
            return new NativeSurface(NativeSurfaceKind.Wayland, waylandDisplay, waylandSurface);
        }

        nint xDisplay = GetPointer(properties, "SDL.window.x11.display");
        long xWindow;
        fixed (byte* nameText = Utf8("SDL.window.x11.window"))
        {
            xWindow = Sdl.SDL_GetNumberProperty(properties, nameText, 0);
        }

        if (xDisplay != 0 && xWindow != 0)
        {
            return new NativeSurface(NativeSurfaceKind.Xlib, xDisplay, (nint)xWindow);
        }

        throw new PlatformNotSupportedException($"No supported native surface for SDL video driver '{VideoDriver}'.");
    }

    /// <summary>
    /// Blocks until at least one event (of any window) arrives, or the timeout elapses, then translates it.
    /// Returns false on timeout. Use a negative timeout to wait forever: zero CPU while idle.
    /// </summary>
    public bool WaitEvent(out PlatformEvent platformEvent, int timeoutMs = -1) => WaitAny(out platformEvent, timeoutMs);

    /// <summary>The next pending event of any window, if there is one.</summary>
    public bool PollEvent(out PlatformEvent platformEvent) => PollAny(out platformEvent);

    /// <inheritdoc cref="WaitEvent"/>
    public static bool WaitAny(out PlatformEvent platformEvent, int timeoutMs = -1)
    {
        if (TakePending(out platformEvent))
        {
            return true;
        }

        SdlEvent sdlEvent;
        if (Sdl.SDL_WaitEventTimeout(&sdlEvent, timeoutMs) == 0)
        {
            platformEvent = default;
            return false;
        }

        WindowMove.Drain();
        platformEvent = Route(in sdlEvent);
        return true;
    }

    /// <inheritdoc cref="PollEvent"/>
    public static bool PollAny(out PlatformEvent platformEvent)
    {
        if (TakePending(out platformEvent))
        {
            return true;
        }

        SdlEvent sdlEvent;
        if (Sdl.SDL_PollEvent(&sdlEvent) == 0)
        {
            platformEvent = default;
            return false;
        }

        WindowMove.Drain();
        platformEvent = Route(in sdlEvent);
        return true;
    }

    private static bool TakePending(out PlatformEvent platformEvent)
    {
        platformEvent = default;
        if (s_pending == null)
        {
            return false;
        }

        if (s_pending.TakePendingText(out platformEvent))
        {
            platformEvent.WindowId = s_pending.Id;
            if (s_pending._pendingLength == 0)
            {
                s_pending = null;
            }

            return true;
        }

        s_pending = null;
        return false;
    }

    // Window, keyboard (keys and text), mouse (motion, buttons, wheel), drop and our own wake events say which
    // window they belong to; device added/removed events put a device id in the same place.
    private static bool HasWindowId(uint type) =>
        type is >= 0x202 and < 0x300 or >= SdlEventType.KeyDown and <= SdlEventType.TextInput
            or >= SdlEventType.MouseMotion and <= SdlEventType.MouseWheel or >= 0x1000 and <= 0x1004
        || (s_wakeType != 0 && type - s_wakeType < 2);

    private static bool IsFinger(uint type) => type is >= SdlEventType.FingerDown and <= SdlEventType.FingerCanceled;

    private static PlatformEvent Route(in SdlEvent sdlEvent)
    {
        Sdl3Window? window = null;
        bool finger = IsFinger(sdlEvent.Type);
        bool hasWindowId = HasWindowId(sdlEvent.Type) || (finger && sdlEvent.Finger.WindowId != 0);
        uint windowId = finger ? sdlEvent.Finger.WindowId : sdlEvent.WindowId;
        if (hasWindowId)
        {
            // An event for a window already closed is dropped.
            if (!OpenWindows.TryGetValue(windowId, out window))
            {
                return default;
            }
        }
        else
        {
            foreach (Sdl3Window any in OpenWindows.Values)
            {
                window = any;
                break;
            }

            if (window == null)
            {
                return sdlEvent.Type == SdlEventType.Quit
                    ? new PlatformEvent { Kind = PlatformEventKind.Quit }
                    : default;
            }
        }

        PlatformEvent platformEvent = window.Translate(in sdlEvent);
        platformEvent.WindowId = hasWindowId ? window.Id : 0;
        if (window._pendingLength > 0)
        {
            s_pending = window;
        }

        return platformEvent;
    }

    // Text input ----------------------------------------------------------------------------------

    private char[] _text = new char[256];       // decoded text of the current SDL text event
    private int _pendingOffset, _pendingLength; // committed text still to hand out (beyond one event's inline capacity)
    private long _pendingTimestamp;
    private byte[] _utf8 = new byte[256];

    private PlatformEventKind _pendingKind = PlatformEventKind.TextInput;

    private bool TakePendingText(out PlatformEvent platformEvent)
    {
        platformEvent = default;
        if (_pendingLength == 0)
        {
            return false;
        }

        platformEvent.Kind = _pendingKind;
        platformEvent.Timestamp = _pendingTimestamp;
        int written = platformEvent.SetText(_text.AsSpan(_pendingOffset, _pendingLength));
        _pendingOffset += written;
        _pendingLength -= written;
        platformEvent.Continued = _pendingLength > 0 && _pendingKind != PlatformEventKind.TextInput;
        return true;
    }

    private int Decode(byte* utf8)
    {
        if (utf8 == null)
        {
            return 0;
        }

        ReadOnlySpan<byte> bytes = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(utf8);
        int needed = System.Text.Encoding.UTF8.GetMaxCharCount(bytes.Length);
        if (_text.Length < needed)
        {
            _text = new char[Math.Max(_text.Length * 2, needed)];
        }

        return System.Text.Encoding.UTF8.GetChars(bytes, _text);
    }

    public void StartTextInput() => Sdl.SDL_StartTextInput(Handle);

    public void StopTextInput() => Sdl.SDL_StopTextInput(Handle);

    // SDL's system cursors, made on first use (SDL_SystemCursor: 0 default, 1 text, 2 wait, 3 crosshair, 4 progress,
    // 5 nwse-resize, 6 nesw-resize, 7 ew-resize, 8 ns-resize, 9 move, 10 not-allowed, 11 pointer). SDL has no open or
    // closed hand: Grab shows the pointing hand and Grabbing the move arrows.
    private static readonly nint[] SystemCursors = new nint[(int)PointerCursor.Progress + 1];
    private static PointerCursor s_cursor;

    public void SetCursor(PointerCursor cursor)
    {
        if (cursor == s_cursor || (uint)cursor >= (uint)SystemCursors.Length)
        {
            return;
        }

        int cursorIndex = (int)cursor;
        if (SystemCursors[cursorIndex] == 0)
        {
            SystemCursors[cursorIndex] = Sdl.SDL_CreateSystemCursor(cursor switch
            {
                PointerCursor.Text => 1,
                PointerCursor.ResizeHorizontal => 7,
                PointerCursor.ResizeVertical => 8,
                PointerCursor.Pointer or PointerCursor.Grab => 11,
                PointerCursor.Grabbing or PointerCursor.Move => 9,
                PointerCursor.Crosshair => 3,
                PointerCursor.NotAllowed => 10,
                PointerCursor.ResizeDiagonalDown => 5,
                PointerCursor.ResizeDiagonalUp => 6,
                PointerCursor.Wait => 2,
                PointerCursor.Progress => 4,
                _ => 0,
            });
        }

        if (SystemCursors[cursorIndex] != 0 && Sdl.SDL_SetCursor(SystemCursors[cursorIndex]) != 0)
        {
            s_cursor = cursor;
        }
    }

    public void SetTextInputArea(RectF area, float caretX)
    {
        // Logical px → window coordinates (what SDL positions in).
        float toWindow = Scale / MathF.Max(0.01f, Sdl.SDL_GetWindowPixelDensity(Handle));
        var rect = new SdlRect
        {
            X = (int)MathF.Floor((area.X + Offset) * toWindow),
            Y = (int)MathF.Floor((area.Y + Offset) * toWindow),
            Width = (int)MathF.Ceiling(area.Width * toWindow),
            Height = (int)MathF.Ceiling(area.Height * toWindow),
        };
        Sdl.SDL_SetTextInputArea(Handle, &rect, (int)MathF.Round(caretX * toWindow));
    }

    public void SetClipboardText(ReadOnlySpan<char> text)
    {
        fixed (byte* utf8 = Utf8Z(text))
        {
            Sdl.SDL_SetClipboardText(utf8);
        }
    }

    // Wayland's and X11's: elsewhere SDL keeps one of its own, which a middle click there would paste, as no app does.
    private bool HasPrimarySelection => VideoDriver is "wayland" or "x11";

    public void SetPrimarySelection(ReadOnlySpan<char> text)
    {
        if (!HasPrimarySelection)
        {
            return;
        }

        fixed (byte* utf8 = Utf8Z(text))
        {
            Sdl.SDL_SetPrimarySelectionText(utf8);
        }
    }

    public int GetPrimarySelection(ref char[] buffer) =>
        HasPrimarySelection ? Decode(Sdl.SDL_GetPrimarySelectionText(), ref buffer) : 0;

    // The text as UTF-8 with a terminating 0, in a buffer kept for it.
    private byte[] Utf8Z(ReadOnlySpan<char> text)
    {
        int needed = System.Text.Encoding.UTF8.GetMaxByteCount(text.Length) + 1;
        if (_utf8.Length < needed)
        {
            _utf8 = new byte[Math.Max(_utf8.Length * 2, needed)];
        }

        int length = System.Text.Encoding.UTF8.GetBytes(text, _utf8);
        _utf8[length] = 0;
        return _utf8;
    }

    public void SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html)
    {
        if (html.IsEmpty)
        {
            SetClipboardText(text);
        }
        else
        {
            SdlClipboard.Set(text, html);
        }
    }

    public int GetClipboardHtml(ref char[] buffer) => SdlClipboard.GetHtml(ref buffer);

    public int GetClipboardText(ref char[] buffer) => Decode(Sdl.SDL_GetClipboardText(), ref buffer);

    // SDL's text into buffer, freed after; its length.
    private static int Decode(byte* clipboard, ref char[] buffer)
    {
        if (clipboard == null)
        {
            return 0;
        }

        try
        {
            ReadOnlySpan<byte> bytes = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(clipboard);
            int needed = System.Text.Encoding.UTF8.GetMaxCharCount(bytes.Length);
            if (buffer.Length < needed)
            {
                buffer = new char[Math.Max(buffer.Length * 2, needed)];
            }

            return System.Text.Encoding.UTF8.GetChars(bytes, buffer);
        }
        finally
        {
            Sdl.SDL_free(clipboard);
        }
    }

    /// <summary>The lines a wheel notch scrolls down and across, Windows' settings, read again on activation.</summary>
    private static uint s_wheelLines = WindowsSettings.WheelLines(), s_wheelChars = WindowsSettings.WheelChars();

    private static KeyModifiers TranslateMods(ushort sdlModifiers)
    {
        KeyModifiers modifiers = 0;
        if ((sdlModifiers & 0x0003) != 0)
        {
            modifiers |= KeyModifiers.Shift;
        }

        if ((sdlModifiers & 0x00C0) != 0)
        {
            modifiers |= KeyModifiers.Ctrl;
        }

        if ((sdlModifiers & 0x0300) != 0)
        {
            modifiers |= KeyModifiers.Alt;
        }

        if ((sdlModifiers & 0x0C00) != 0)
        {
            modifiers |= KeyModifiers.Meta;
        }

        return modifiers;
    }

    // The first finger down while none is, until it lifts; others are left out.
    private bool _touching;
    private ulong _touchFinger;

    private void TranslateFinger(
        in SdlTouchFingerEvent finger, ref PlatformEvent platformEvent, float toLogical, float offset)
    {
        bool first = finger.Type == SdlEventType.FingerDown && !_touching;
        if (!first && !(_touching && finger.FingerId == _touchFinger))
        {
            return;
        }

        platformEvent.Kind = finger.Type switch
        {
            SdlEventType.FingerDown => PlatformEventKind.TouchDown,
            SdlEventType.FingerMotion => PlatformEventKind.TouchMove,
            SdlEventType.FingerUp => PlatformEventKind.TouchUp,
            _ => PlatformEventKind.TouchCancel,
        };
        _touching = platformEvent.Kind is PlatformEventKind.TouchDown or PlatformEventKind.TouchMove;
        _touchFinger = finger.FingerId;
        int width, height;
        Sdl.SDL_GetWindowSize(Handle, &width, &height);
        platformEvent.X = (finger.X * width * toLogical) - offset;
        platformEvent.Y = (finger.Y * height * toLogical) - offset;
    }

    private PlatformEvent Translate(in SdlEvent sdlEvent)
    {
        var platformEvent = new PlatformEvent { Timestamp = ToStopwatch(sdlEvent.Timestamp) };
        // SDL reports pointer positions in window coordinates. Convert to logical pixels:
        // window coords × pixel density = physical px; ÷ display scale = logical px.
        float toLogical = Sdl.SDL_GetWindowPixelDensity(Handle) / Scale, offset = Offset;
        if (sdlEvent.Type == _wakeType && _wakeType != 0)
        {
            platformEvent.Kind = PlatformEventKind.PresentationChanged;
            return platformEvent;
        }

        if (sdlEvent.Type == _wakeType + 1 && _wakeType != 0)
        {
            if (Interlocked.CompareExchange(ref _maximizeAfterPresent, 0, MaximizeAsked) == MaximizeAsked)
            {
                Sdl.SDL_MaximizeWindow(Handle);
            }

            platformEvent.Kind = PlatformEventKind.Wake;
            return platformEvent;
        }

        TrackBounds(sdlEvent);
        if (Diagnostics.ResizeTrace.Enabled && sdlEvent.Type >= 0x200 && sdlEvent.Type < 0x300)
        {
            (int pixelWidth, int pixelHeight) = PixelSize;
            Diagnostics.ResizeTrace.Log(
                "main", $"SDL window event 0x{sdlEvent.Type:X3} pixels {pixelWidth}x{pixelHeight}");
        }

        switch (sdlEvent.Type)
        {
            case SdlEventType.Quit:
                platformEvent.Kind = PlatformEventKind.Quit;
                break;
            case SdlEventType.WindowCloseRequested:
                platformEvent.Kind = PlatformEventKind.CloseRequested;
                break;
            case SdlEventType.WindowResized:
            case SdlEventType.WindowPixelSizeChanged:
            case SdlEventType.WindowDisplayScaleChanged:
            case SdlEventType.WindowShown:
            case SdlEventType.WindowRestored:
            case SdlEventType.WindowExposed:
                TranslateSizeChange(sdlEvent.Type, ref platformEvent);
                break;
            case SdlEventType.WindowDisplayChanged:
                platformEvent.Kind = PlatformEventKind.DisplayChanged;
                break;
            case SdlEventType.SystemThemeChanged:
                platformEvent.Kind = PlatformEventKind.SystemThemeChanged;
                platformEvent.SystemTheme = SystemTheme;
                break;
            case SdlEventType.WindowMaximized:
                UpdateFrame();
                platformEvent.Kind = PlatformEventKind.WindowStateChanged; // the host compares and tells the app
                break;
            case SdlEventType.WindowFocusGained:
                s_wheelLines = WindowsSettings.WheelLines(); // no message says the setting changed
                s_wheelChars = WindowsSettings.WheelChars();
                platformEvent.Kind = PlatformEventKind.Activated;
                break;
            case SdlEventType.WindowFocusLost:
                platformEvent.Kind = PlatformEventKind.Deactivated;
                break;
            case SdlEventType.WindowHidden:
            case SdlEventType.WindowMinimized:
                platformEvent.Kind = PlatformEventKind.Hidden;
                break;
            case SdlEventType.WindowMouseLeave:
                platformEvent.Kind = PlatformEventKind.PointerLeave;
                break;
            case SdlEventType.MouseMotion when sdlEvent.Motion.Which == SdlEventType.TouchMouse:
            case SdlEventType.MouseButtonDown when sdlEvent.Button.Which == SdlEventType.TouchMouse:
            case SdlEventType.MouseButtonUp when sdlEvent.Button.Which == SdlEventType.TouchMouse:
                break; // made by SDL from a touch, which comes as touch events
            case SdlEventType.FingerDown:
            case SdlEventType.FingerMotion:
            case SdlEventType.FingerUp:
            case SdlEventType.FingerCanceled:
                TranslateFinger(in sdlEvent.Finger, ref platformEvent, toLogical, offset);
                break;
            case SdlEventType.MouseMotion:
                platformEvent.Kind = PlatformEventKind.PointerMove;
                platformEvent.X = (sdlEvent.Motion.X * toLogical) - offset;
                platformEvent.Y = (sdlEvent.Motion.Y * toLogical) - offset;
                platformEvent.Modifiers = TranslateMods(Sdl.SDL_GetModState());
                break;
            case SdlEventType.MouseButtonDown:
            case SdlEventType.MouseButtonUp:
                TranslateButton(in sdlEvent, ref platformEvent, toLogical, offset);
                break;
            case SdlEventType.TextInput:
                {
                    int length = Decode(sdlEvent.TextInput.Text);
                    platformEvent.Kind = PlatformEventKind.TextInput;
                    HoldRest(ref platformEvent, length);
                    break;
                }
            case SdlEventType.TextEditing:
                TranslateEditing(in sdlEvent, ref platformEvent);
                break;
            case SdlEventType.KeyDown:
            case SdlEventType.KeyUp:
                platformEvent.Kind = sdlEvent.Type == SdlEventType.KeyDown
                    ? PlatformEventKind.KeyDown
                    : PlatformEventKind.KeyUp;
                platformEvent.Key = (int)sdlEvent.Key.Key;
                platformEvent.Repeat = sdlEvent.Key.Repeat != 0;
                platformEvent.Modifiers = TranslateMods(sdlEvent.Key.Mod);
                break;
            case SdlEventType.MouseWheel:
                TranslateWheel(in sdlEvent, ref platformEvent, toLogical, offset);
                break;
            case SdlEventType.DropBegin:
                platformEvent.Kind = PlatformEventKind.DropBegin;
                break;
            case SdlEventType.DropPosition:
                platformEvent.Kind = PlatformEventKind.DropPosition;
                platformEvent.X = (sdlEvent.Drop.X * toLogical) - offset;
                platformEvent.Y = (sdlEvent.Drop.Y * toLogical) - offset;
                break;
            case SdlEventType.DropComplete:
                platformEvent.Kind = PlatformEventKind.DropComplete;
                platformEvent.X = (sdlEvent.Drop.X * toLogical) - offset;
                platformEvent.Y = (sdlEvent.Drop.Y * toLogical) - offset;
                break;
            case SdlEventType.DropFile:
            case SdlEventType.DropText:
                {
                    // A path or text of any length: handed out MaxText characters at a time, Continued on all but the
                    // last.
                    int length = Decode(sdlEvent.Drop.Data);
                    platformEvent.Kind = sdlEvent.Type == SdlEventType.DropFile
                        ? PlatformEventKind.DropFile
                        : PlatformEventKind.DropText;
                    platformEvent.X = (sdlEvent.Drop.X * toLogical) - offset;
                    platformEvent.Y = (sdlEvent.Drop.Y * toLogical) - offset;
                    HoldRest(ref platformEvent, length);
                    platformEvent.Continued = _pendingLength > 0;
                    break;
                }
            default:
                platformEvent.Kind = PlatformEventKind.None;
                break;
        }

        return platformEvent;
    }

    // The window was resized, shown, restored or exposed, or its scale changed: Resized when its size, scale or inset
    // differ from the last told, else what it was.
    private void TranslateSizeChange(uint type, ref PlatformEvent platformEvent)
    {
        if (!IsShown)
        {
            NoteShown();
        }

        UpdateFrame();
        (int width, int height) = PixelSize;
        float scale = Scale;
        int inset = Inset;
        platformEvent.Width = width;
        platformEvent.Height = height;
        platformEvent.Scale = scale;
        platformEvent.Inset = inset;
        bool unchanged = width == _lastPixelWidth && height == _lastPixelHeight
            && scale == _lastScale && inset == _lastInset;
        if (unchanged && type != SdlEventType.WindowShown)
        {
            // Exposed at an unchanged size still needs a frame: during an interactive resize SDL's
            // Wayland backend sends it once per new configure and only acks (and reports the new
            // size) at the next frame callback, which our present triggers. No present, no resize.
            platformEvent.Kind = type switch
            {
                SdlEventType.WindowExposed => PlatformEventKind.Exposed,
                SdlEventType.WindowRestored => PlatformEventKind.Shown,
                _ => PlatformEventKind.None,
            };
            return;
        }

        (_lastPixelWidth, _lastPixelHeight, _lastScale, _lastInset) = (width, height, scale, inset);
        _density = Sdl.SDL_GetWindowPixelDensity(Handle);
        ReassertPresented();
        platformEvent.Kind = PlatformEventKind.Resized;
    }

    private static void TranslateButton(
        in SdlEvent sdlEvent, ref PlatformEvent platformEvent, float toLogical, float offset)
    {
        platformEvent.Kind = sdlEvent.Type == SdlEventType.MouseButtonDown
            ? PlatformEventKind.PointerDown
            : PlatformEventKind.PointerUp;
        platformEvent.Button = sdlEvent.Button.Button switch
        {
            1 => PointerButton.Left,
            2 => PointerButton.Middle,
            3 => PointerButton.Right,
            4 => PointerButton.Back,
            5 => PointerButton.Forward,
            _ => PointerButton.None
        };
        platformEvent.X = (sdlEvent.Button.X * toLogical) - offset;
        platformEvent.Y = (sdlEvent.Button.Y * toLogical) - offset;
        platformEvent.Clicks = sdlEvent.Button.Clicks;
        // Ctrl+click picks a row, Shift+click a range
        platformEvent.Modifiers = TranslateMods(Sdl.SDL_GetModState());
    }

    // A composition being typed: its text (shown cut short past MaxText) and where its cursor is.
    private void TranslateEditing(in SdlEvent sdlEvent, ref PlatformEvent platformEvent)
    {
        int length = Decode(sdlEvent.Edit.Text);
        platformEvent.Kind = PlatformEventKind.TextEditing;
        platformEvent.SetText(_text.AsSpan(0, length));
        // SDL counts the cursor in code points; we index UTF-16.
        int cursor = -1;
        if (sdlEvent.Edit.Start >= 0)
        {
            cursor = 0;
            int textLength = platformEvent.TextLength;
            for (int codepoint = 0; codepoint < sdlEvent.Edit.Start && cursor < textLength; codepoint++)
            {
                bool pair = char.IsHighSurrogate(_text[cursor]) && cursor + 1 < textLength;
                cursor += pair ? 2 : 1;
            }
        }

        platformEvent.EditCursor = cursor;
    }

    // A notch is the OS's lines (WheelStep); trackpads deliver fractional notches.
    private void TranslateWheel(in SdlEvent sdlEvent, ref PlatformEvent platformEvent, float toLogical, float offset)
    {
        float flip = sdlEvent.Wheel.Direction == 1 ? -1 : 1;
        (int pixelWidth, int pixelHeight) = PixelSize;
        float across = WheelStep.NotchPixels(s_wheelChars, pixelWidth / Scale);
        float down = WheelStep.NotchPixels(s_wheelLines, pixelHeight / Scale);
        platformEvent.Kind = PlatformEventKind.Wheel;
        platformEvent.X = (sdlEvent.Wheel.MouseX * toLogical) - offset;
        platformEvent.Y = (sdlEvent.Wheel.MouseY * toLogical) - offset;
        platformEvent.DeltaX = sdlEvent.Wheel.X * flip * across;
        platformEvent.DeltaY = -sdlEvent.Wheel.Y * flip * down;
        platformEvent.Modifiers = TranslateMods(Sdl.SDL_GetModState());
    }

    // The event takes the first MaxText characters of the decoded text; the rest follow as further events of its
    // kind, before SDL's next event.
    private void HoldRest(ref PlatformEvent platformEvent, int length)
    {
        int written = platformEvent.SetText(_text.AsSpan(0, length));
        _pendingKind = platformEvent.Kind;
        _pendingOffset = written;
        _pendingLength = length - written;
        _pendingTimestamp = platformEvent.Timestamp;
    }

    private long ToStopwatch(ulong sdlNs)
    {
        if (sdlNs == 0)
        {
            return Stopwatch.GetTimestamp();
        }

        ulong nowNs = Sdl.SDL_GetTicksNS();
        double ageNs = nowNs > sdlNs ? nowNs - sdlNs : 0;
        return Stopwatch.GetTimestamp() - (long)(ageNs * _ticksPerNanosecond);
    }

    private static nint GetPointer(uint properties, string name)
    {
        fixed (byte* nameText = Utf8(name))
        {
            return Sdl.SDL_GetPointerProperty(properties, nameText, 0);
        }
    }

    /// <summary>The SDL hints set before SDL starts.</summary>
    internal static readonly (string Name, string Value)[] Hints =
    [
        // Let the window manager compositor stay in charge on X11; keep the screensaver policy default.
        ("SDL_VIDEO_X11_NET_WM_BYPASS_COMPOSITOR", "0"),
        // We draw the composition (preedit) ourselves at the caret; the IME draws only its candidate list.
        ("SDL_IME_IMPLEMENTED_UI", "composition"),
        // Closing a window is the app's decision (it may keep it open, or close the others first): no automatic quit.
        ("SDL_QUIT_ON_LAST_WINDOW_CLOSE", "0"),
        // The click that brings a window forward also presses what it lands on, as on Windows and Linux desktops:
        // SDL drops a press within 10 ms of the window gaining focus on Wayland, X11 and Windows without it. A Mac
        // app takes the first click only where it chooses to, so it's left alone there.
        ("SDL_MOUSE_FOCUS_CLICKTHROUGH", OperatingSystem.IsMacOS() ? "0" : "1"),
    ];

    private static void SetHint(string name, string value)
    {
        fixed (byte* nameText = Utf8(name))
        fixed (byte* valueText = Utf8(value))
        {
            Sdl.SDL_SetHint(nameText, valueText);
        }
    }

    private static byte[] Utf8(string text)
    {
        int len = System.Text.Encoding.UTF8.GetByteCount(text);
        byte[] bytes = new byte[len + 1];
        System.Text.Encoding.UTF8.GetBytes(text, bytes);
        return bytes;
    }

    public void Dispose()
    {
        if (Handle == 0)
        {
            return;
        }

        if (_metalView != 0)
        {
            Sdl.SDL_Metal_DestroyView(_metalView);
            _metalView = 0;
        }

        OpenWindows.Remove(Id);
        if (_toplevel != 0)
        {
            WindowMove.Unhook(_toplevel);
            _toplevel = 0;
        }

        if (s_pending == this)
        {
            s_pending = null;
        }

        lock (_frameLock)
        {
            _waylandViewport = 0;
        }

        Sdl.SDL_DestroyWindow(Handle);
        Handle = 0;
        if (--s_initCount == 0)
        {
            for (int i = 0; i < SystemCursors.Length; i++)
            {
                if (SystemCursors[i] != 0)
                {
                    Sdl.SDL_DestroyCursor(SystemCursors[i]);
                    SystemCursors[i] = 0;
                }
            }

            s_cursor = PointerCursor.Default;
            // The windows' share of video only: SDL_Quit stopped it for the whole process, under renderers' devices.
            Sdl.SDL_QuitSubSystem(Sdl.InitVideo);
            s_wakeType = 0;
        }
    }
}
