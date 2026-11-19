using System.Globalization;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GpuCs.Platform.Sdl3;

/// <summary>
/// An SDL3 desktop window. Must be created, pumped and disposed on the process main thread
/// (an SDL/OS requirement). It exposes only platform-neutral types to the rest of the framework.
/// <para>SDL has one event queue for the process: <see cref="WaitAny"/>/<see cref="PollAny"/> take the next event
/// of any window, translated by the window it belongs to (its scale, its text state) and stamped with its
/// <see cref="PlatformEvent.WindowId"/>. Events of no window (quit) carry 0.</para>
/// </summary>
public sealed unsafe class Sdl3Window : IDisposable, ITextInputHost, IWindowControls
{
    private nint _window;
    private nint _metalView;
    private int _lastPixelW, _lastPixelH;
    private float _lastScale;
    private nint _waylandViewport; // SDL's wp_viewport for the window, 0 off Wayland
    private volatile float _density = 1; // pixels per window unit, written on the main thread for the render thread
    private int _lastInset;
    private readonly double _nsToStopwatch = Stopwatch.Frequency / 1e9;

    public string VideoDriver { get; }

    /// <summary>SDL's id for this window: <see cref="PlatformEvent.WindowId"/> of its events.</summary>
    public uint Id { get; }

    // Main thread only (SDL's rule for windows and events).
    private static readonly Dictionary<uint, Sdl3Window> s_windows = [];
    private static int s_initCount;
    private static uint s_wakeType;
    private static Sdl3Window? s_pending; // the window whose text event is still being handed out in pieces

    /// <summary>Windows open now.</summary>
    public static int OpenCount => s_windows.Count;

    /// <summary>Who draws the title bar and frame: with <see cref="WindowFrame.Custom"/>, the app.</summary>
    public WindowFrame Frame { get; }

    public Sdl3Window(string title, int width, int height, bool resizable = true, WindowFrame frame = WindowFrame.System)
    {
        Frame = frame;
        _resizable = resizable;
        Sdl.EnsureResolver();
        // Let the window manager compositor stay in charge on X11; keep the screensaver policy default.
        SetHint("SDL_VIDEO_X11_NET_WM_BYPASS_COMPOSITOR", "0");
        // We draw the composition (preedit) ourselves at the caret; the IME draws only its candidate list.
        SetHint("SDL_IME_IMPLEMENTED_UI", "composition");
        // Closing a window is the app's decision (it may keep it open, or close the others first): no automatic quit.
        SetHint("SDL_QUIT_ON_LAST_WINDOW_CLOSE", "0");
        if (s_initCount == 0 && Sdl.SDL_Init(Sdl.InitVideo) == 0) throw new InvalidOperationException("SDL_Init failed: " + Sdl.GetError());
        s_initCount++;

        VideoDriver = Marshal.PtrToStringUTF8((nint)Sdl.SDL_GetCurrentVideoDriver()) ?? "?";
        ulong flags = (resizable ? Sdl.WindowResizable : 0) | Sdl.WindowHighPixelDensity | Sdl.WindowHidden;
        if (OperatingSystem.IsMacOS()) flags |= 0x20000000; // SDL_WINDOW_METAL
        if (frame == WindowFrame.Custom) flags |= Sdl.WindowBorderless;
        // Wayland: a frame of our own has a margin round it for its shadow, transparent, and part of the surface.
        if (frame == WindowFrame.Custom && VideoDriver == "wayland" && Environment.GetEnvironmentVariable("GPUCS_NO_SHADOW") != "1")
        {
            flags |= Sdl.WindowTransparent;
            _ownShadow = true;
            _margin = ShadowMargin;
        }
        int m = (int)_margin;
        fixed (byte* t = Utf8(title))
        {
            _window = Sdl.SDL_CreateWindow(t, width + 2 * m, height + 2 * m, flags);
        }
        if (_window == 0)
        {
            if (--s_initCount == 0) Sdl.SDL_Quit();
            throw new InvalidOperationException("SDL_CreateWindow failed: " + Sdl.GetError());
        }
        Id = Sdl.SDL_GetWindowID(_window);
        s_windows[Id] = this;
        // The size asked for is logical. Where window units are physical pixels (X11, Windows) the
        // pixel density is 1 even on a scaled display, so scale the window up to keep its logical size;
        // otherwise a 900x640 window at 200% gave a 450x320 layout. (Wayland and macOS report a density
        // equal to the scale and size windows in logical units already.)
        float scale = Scale, density = Sdl.SDL_GetWindowPixelDensity(_window);
        if (scale != 1 && MathF.Abs(density - 1) < 0.01f)
            Sdl.SDL_SetWindowSize(_window, (int)MathF.Round(width * scale), (int)MathF.Round(height * scale));
        if (frame == WindowFrame.Custom)
        {
            // The edges resize the window; the title bar's drag, double click and menu are the app's (WindowMove).
            Sdl.SDL_SetWindowHitTest(_window, &HitTest, (void*)(nint)Id);
            if (VideoDriver == "wayland") WindowMove.PrepareWayland(GetPointer(Sdl.SDL_GetWindowProperties(_window), "SDL.window.wayland.display"));
            if (OperatingSystem.IsWindows())
            {
                // An overlapped window to the system, with the whole of it the client area: DWM draws the shadow.
                _hwnd = GetPointer(Sdl.SDL_GetWindowProperties(_window), "SDL.window.win32.hwnd");
                if (_hwnd != 0) WindowsFrame.Apply(_hwnd);
            }
        }
        else if (OperatingSystem.IsWindows())
        {
            // The system's frame: our procedure is still put in front, for what is asked of every window (UI Automation).
            nint hwnd = GetPointer(Sdl.SDL_GetWindowProperties(_window), "SDL.window.win32.hwnd");
            if (hwnd != 0) WindowsFrame.Attach(hwnd);
        }
        if (VideoDriver == "wayland") _waylandViewport = GetPointer(Sdl.SDL_GetWindowProperties(_window), "SDL.window.wayland.viewport");
        _density = Sdl.SDL_GetWindowPixelDensity(_window);
        if (s_wakeType == 0) s_wakeType = Sdl.SDL_RegisterEvents(2); // presentation changed, plain wake
        _wakeType = s_wakeType;
        if (Environment.GetEnvironmentVariable("GPUCS_BENCH_WHEEL") is { Length: > 0 } wheel) StartBench(wheel, key: false);
        else if (Environment.GetEnvironmentVariable("GPUCS_BENCH_KEY") is { Length: > 0 } key) StartBench(key, key: true);
    }

    /// <summary>
    /// Bench aids. After <c>delay</c> seconds a thread queues input <c>hz</c> times a second for <c>seconds</c>, then
    /// asks the app to quit, so the session summary prints. The events go through SDL's queue like real ones, and the
    /// desktop's pointer and keyboard are left alone.
    /// <para>GPUCS_BENCH_WHEEL="x,y,hz,seconds,delay[,notches]": wheel steps at window point (x, y), the direction
    /// flipping every 1.5 s.</para>
    /// <para>GPUCS_BENCH_KEY="keycode,hz,seconds,delay": presses and releases an SDL keycode (0x40000051 is Down).</para>
    /// </summary>
    private void StartBench(string spec, bool key)
    {
        string[] a = spec.Split(',');
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        int at = key ? 1 : 2;
        float x = key ? 0 : float.Parse(a[0], inv), y = key ? 0 : float.Parse(a[1], inv);
        float notches = !key && a.Length > 5 ? float.Parse(a[5], inv) : 1;
        uint code = key ? (a[0].StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? uint.Parse(a[0].AsSpan(2), NumberStyles.HexNumber, inv) : uint.Parse(a[0], inv)) : 0;
        double hz = double.Parse(a[at], inv), seconds = double.Parse(a[at + 1], inv), delay = double.Parse(a[at + 2], inv);
        uint id = Id;
        var thread = new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(delay));
            int n = (int)(seconds * hz);
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < n; i++)
            {
                long due = start + (long)(i / hz * Stopwatch.Frequency);
                while (Stopwatch.GetTimestamp() < due)
                {
                    double left = (due - Stopwatch.GetTimestamp()) / (double)Stopwatch.Frequency;
                    if (left > 0.002) Thread.Sleep(1); else Thread.SpinWait(50);
                }
                SdlEvent e = default;
                if (key)
                {
                    e.Key.Type = SdlEventType.KeyDown;
                    e.Key.Timestamp = Sdl.SDL_GetTicksNS();
                    e.Key.WindowId = id;
                    e.Key.Key = code;
                    e.Key.Down = 1;
                    Sdl.SDL_PushEvent(&e);
                    e.Key.Type = SdlEventType.KeyUp;
                    e.Key.Down = 0;
                }
                else
                {
                    e.Wheel.Type = SdlEventType.MouseWheel;
                    e.Wheel.WindowId = id;
                    e.Wheel.Y = (int)(i / (1.5 * hz)) % 2 == 0 ? -notches : notches;
                    e.Wheel.MouseX = x;
                    e.Wheel.MouseY = y;
                }
                e.Timestamp = Sdl.SDL_GetTicksNS();
                Sdl.SDL_PushEvent(&e);
            }
            Thread.Sleep(500);
            SdlEvent q = default;
            q.Type = SdlEventType.Quit;
            q.Timestamp = Sdl.SDL_GetTicksNS();
            Sdl.SDL_PushEvent(&q);
        }) { IsBackground = true, Name = "bench input" };
        thread.Start();
    }

    private readonly uint _wakeType;

    /// <summary>
    /// Makes this window a child of <paramref name="parent"/> (kept above it, and closed with it by some
    /// window managers); <paramref name="modal"/> also asks the platform to block the parent's input.
    /// </summary>
    public void SetParent(Sdl3Window? parent, bool modal)
    {
        Sdl.SDL_SetWindowParent(_window, parent?._window ?? 0);
        if (parent != null) Sdl.SDL_SetWindowModal(_window, modal ? (byte)1 : (byte)0);
    }

    /// <summary>Asks the window manager to raise the window and give it focus.</summary>
    public void Raise() => Sdl.SDL_RaiseWindow(_window);

    public void SetMinimumSize(int width, int height)
    {
        (_minW, _minH) = (width, height);
        // Until Show has the toplevel's configures (WindowMove.HookToplevel), SDL takes them as the surface's size,
        // and its minimum, the margin included, keeps the first from shrinking the window into its margin.
        int m = _ownShadow && _toplevel == 0 ? (int)_margin : 0;
        Sdl.SDL_SetWindowMinimumSize(_window, width + 2 * m, height + 2 * m);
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
    private static readonly FrameStyle s_style = FrameStyle.Current;
    private static float ShadowMargin => s_style.Margin;
    private static float ResizeOutside => s_style.ResizeOutside;
    private readonly bool _ownShadow;
    private float _margin;
    private int _frameW, _frameH, _frameMargin = -1; // the geometry last sent, under _frameLock
    private nint _toplevel;
    // Whether the render thread has presented, under _frameLock; and the margin of each surface size configured
    // lately, newest last, for it to find the margin a frame was drawn with.
    private readonly Lock _frameLock = new();
    private bool _dragging; // the compositor's last configure said its edge is being dragged, under _frameLock
    private bool _presenting;
    private readonly (int W, int H, int Margin)[] _configured = new (int, int, int)[8];
    private int _configuredCount;
    private int _presentedW, _presentedH; // logical size of the last frame presented, under _frameLock

    // KWin moves a window by the gravity of the configure acked before a commit, and when a commit changes the window's
    // size with none acked, by its own: from the centre. While the edge is dragged the geometry goes with the frame
    // drawn for it (BeforePresent), and with the GPU busy a frame drawn for the size before took SDL's ack with it,
    // its size unchanged, and the next frame, the new size, went with none: the right edge dragged to the minimum,
    // 1020 to 1000, and KWin moved the window 10 px right (KWin 6.8, XdgToplevelWindow::handleRoleCommit,
    // preferredSpontaneousGravity). So under KWin a commit changing the size during a drag acks the configure of the
    // size its frame was drawn for, the newest of that size. Not simply the newest: acked with a frame drawn for an
    // older size, it went with that frame, and the frame of its own size after it had none, 30 px in a fast drag.
    // SDL acks too, which KWin takes as it takes any ack (wlroots would not: an ack it has had is an error).
    internal nint XdgSurface { get; private set; }
    private readonly (uint Serial, int W, int H)[] _serials = new (uint, int, int)[16];
    private int _serialCount;
    private int _configureW, _configureH; // the surface size of the toplevel configure before its serial
    private uint _ackedSerial; // the last configure we acked; with the above, under _frameLock

    internal void OnSurfaceConfigure(uint serial)
    {
        lock (_frameLock) _serials[_serialCount++ % _serials.Length] = (serial, _configureW, _configureH);
    }

    // Under _frameLock: acks the newest configure of this surface size, if it's newer than the last we acked.
    private void AckConfigureOfSize(int w, int h)
    {
        for (int i = _serialCount - 1; i >= 0 && i >= _serialCount - _serials.Length; i--)
        {
            (uint serial, int cw, int ch) = _serials[i % _serials.Length];
            if (cw != w || ch != h) continue;
            if (serial > _ackedSerial)
            {
                WindowMove.AckConfigure(XdgSurface, serial);
                _ackedSerial = serial;
            }
            return;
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

    /// <summary>A configure from the compositor, before SDL takes it: its size is the window's, SDL's is the surface's.</summary>
    internal void OnConfigure(ref int width, ref int height, bool floating, bool resizing)
    {
        _margin = floating ? ShadowMargin : 0;
        lock (_frameLock)
        {
            _dragging = resizing;
            (_configureW, _configureH) = (0, 0);
        }
        if (width <= 0 || height <= 0) return; // SDL keeps its size, the surface's
        int m = (int)_margin;
        width += 2 * m;
        height += 2 * m;
        lock (_frameLock) (_configureW, _configureH) = (width, height);
        UpdateFrame(width, height);
    }

    private void UpdateFrame()
    {
        if (!_ownShadow) return;
        int w, h;
        Sdl.SDL_GetWindowSize(_window, &w, &h);
        UpdateFrame(w, h);
    }

    // While the edge is dragged the geometry goes with the frame drawn for it. Sent here as each configure came, the
    // next commit, a frame drawn for the old size, carried the new one, and KWin moved the window sideways for a
    // frame, 78, 52 and 12 px in one fast drag of the right edge. So during a drag the render thread sends it
    // (BeforePresent) and this keeps each size's margin for it. Otherwise it goes here, as the configure comes:
    // an older frame's size committed then is taken by KWin as the size the window wants, which at startup left the
    // Gallery at its own default size rather than the one the compositor gave it.
    private void UpdateFrame(int w, int h)
    {
        int m = (int)_margin;
        if (!_ownShadow) return;
        lock (_frameLock)
        {
            if (_configuredCount == 0 || _configured[(_configuredCount - 1) % _configured.Length] != (w, h, m))
                _configured[_configuredCount++ % _configured.Length] = (w, h, m);
            if (!_presenting || !_dragging) SendFrame(w, h, m);
        }
    }

    // Under _frameLock, on either thread (requests on a Wayland proxy are thread safe).
    private void SendFrame(int w, int h, int m)
    {
        if (w == _frameW && h == _frameH && m == _frameMargin) return;
        (_frameW, _frameH, _frameMargin) = (w, h, m);
        uint props = Sdl.SDL_GetWindowProperties(_window);
        WindowMove.SetFrame(GetPointer(props, "SDL.window.wayland.xdg_surface"), GetPointer(props, "SDL.window.wayland.surface"),
            m, m, Math.Max(1, w - 2 * m), Math.Max(1, h - 2 * m), (int)ResizeOutside);
    }

    /// <summary>
    /// Called by the render thread just before it presents a frame of this many pixels (the surface's). On Wayland
    /// the commit that carries the frame carries what was drawn: the window's geometry in it, with the margin of the
    /// configure it was drawn for, and the viewport at its size rather than the size SDL last acked
    /// (<see cref="WaylandViewport"/>). A frame is shown where and as it was drawn, from the top-left.
    /// </summary>
    public void BeforePresent(int pixelWidth, int pixelHeight)
    {
        if (_waylandViewport == 0) return;
        (int w, int h) = WaylandViewport.Logical(pixelWidth, pixelHeight, _density);
        lock (_frameLock)
        {
            (_presentedW, _presentedH) = (w, h);
            WaylandViewport.Set(_waylandViewport, w, h);
            if (!_ownShadow || _toplevel == 0 || !_dragging) return;
            _presenting = true;
            int m = _frameMargin < 0 ? (int)_margin : _frameMargin;
            for (int i = _configuredCount - 1; i >= 0 && i >= _configuredCount - _configured.Length; i--)
            {
                (int cw, int ch, int cm) = _configured[i % _configured.Length];
                if (cw == w && ch == h) { m = cm; break; }
            }
            bool resized = w != _frameW || h != _frameH || m != _frameMargin;
            if (resized && WindowMove.IsKWin && XdgSurface != 0) AckConfigureOfSize(w, h);
            SendFrame(w, h, m);
        }
    }

    // SDL has just set the viewport to the window's new size. A frame the render thread presented before that may
    // not be committed yet (Mesa commits from a thread of its own once the GPU is done, 50 ms later on lavapipe):
    // set it back to that frame's size, which the next frame's own BeforePresent replaces.
    private void ReassertViewport()
    {
        if (_waylandViewport == 0) return;
        lock (_frameLock)
        {
            if (_presentedW > 0) WaylandViewport.Set(_waylandViewport, _presentedW, _presentedH);
        }
    }

    private readonly bool _resizable;

    /// <summary>How far in from the edge of a window without a system frame a press resizes it, logical px.</summary>
    public const float ResizeBorder = 6;
    // A press this far along an edge from a corner resizes from the corner.
    private const float ResizeCorner = 16;

    /// <summary>
    /// Windows holds the thread in a loop of its own while a window's edge is dragged to resize it, and nothing of the
    /// app's runs until the button is let go. This is called from inside that loop after each size change, once the
    /// event is queued, and the host handles what is pending and publishes, so the window redraws as it is resized.
    /// Set by the host; nothing calls it elsewhere.
    /// </summary>
    public static Action<uint>? ModalPump { get; set; }

    /// <summary>
    /// Called from Windows' size loop with the size in pixels the window is about to be given, before it is resized (the
    /// host lays out and presents at it, so the window is never shown stretched). Set by the host.
    /// </summary>
    public static Action<uint, int, int>? ModalSizing { get; set; }

    internal static void PumpSizing(nint hwnd, int width, int height)
    {
        Sdl3Window? w = ByHandle(hwnd);
        if (w != null) ModalSizing?.Invoke(w.Id, width, height);
    }

    internal static void PumpModal(nint hwnd)
    {
        Sdl3Window? w = ByHandle(hwnd);
        if (w != null) ModalPump?.Invoke(w.Id);
    }

    // Windows: the handle of a window with a frame of our own, which Windows' own commands then drive (WindowsFrame).
    private readonly nint _hwnd;

    /// <summary>The window's native handle on Windows (any frame), 0 elsewhere.</summary>
    public nint NativeHandle => OperatingSystem.IsWindows() ? GetPointer(Sdl.SDL_GetWindowProperties(_window), "SDL.window.win32.hwnd") : 0;

    /// <summary>
    /// Windows: answers a <c>WM_GETOBJECT</c> (a UI Automation client asking for the window's provider): true with the
    /// result to return, or false for SDL's. Set by the host; called on the main thread inside the window procedure.
    /// </summary>
    public delegate bool GetObjectHandler(nint window, nint wParam, nint lParam, out nint result);
    public static GetObjectHandler? GetObject { get; set; }

    public bool IsMaximized => _hwnd != 0 && OperatingSystem.IsWindows()
        ? WindowsFrame.IsMaximized(_hwnd)
        : (Sdl.SDL_GetWindowFlags(_window) & Sdl.WindowMaximized) != 0;

    public void Minimize()
    {
        if (_hwnd != 0 && OperatingSystem.IsWindows()) WindowsFrame.Minimize(_hwnd);
        else Sdl.SDL_MinimizeWindow(_window);
    }

    public void ToggleMaximize()
    {
        if (_hwnd != 0 && OperatingSystem.IsWindows()) WindowsFrame.ToggleMaximize(_hwnd);
        else if (IsMaximized) Sdl.SDL_RestoreWindow(_window);
        else Sdl.SDL_MaximizeWindow(_window);
    }

    public bool BeginMove()
    {
        if (_hwnd != 0 && OperatingSystem.IsWindows()) return WindowsFrame.BeginMove(_hwnd);
        uint props = Sdl.SDL_GetWindowProperties(_window);
        if (VideoDriver == "wayland") return WindowMove.WaylandMove(GetPointer(props, "SDL.window.wayland.xdg_toplevel"));
        if (VideoDriver == "x11")
        {
            float x, y;
            Sdl.SDL_GetGlobalMouseState(&x, &y);
            long xWindow;
            fixed (byte* n = Utf8("SDL.window.x11.window")) xWindow = Sdl.SDL_GetNumberProperty(props, n, 0);
            return WindowMove.X11Move(GetPointer(props, "SDL.window.x11.display"), (nint)xWindow, (int)x, (int)y);
        }
        return false; // macOS: not done yet
    }

    /// <inheritdoc/>
    public void SetMaximizeButton(RectF rect)
    {
        if (_hwnd == 0 || !OperatingSystem.IsWindows()) return;
        float s = WindowUnitsPerLogical;
        WindowsFrame.SetMaximizeButton(_hwnd, (int)MathF.Floor(rect.X * s), (int)MathF.Floor(rect.Y * s),
            (int)MathF.Ceiling(rect.Width * s), (int)MathF.Ceiling(rect.Height * s));
    }

    // Windows: the pointer is over the maximise button as the system's non-client area, which SDL isn't told of. These
    // tell the app, as SDL's own pointer events do (window pixels).
    internal static void PushPointerMove(nint hwnd, int x, int y)
    {
        Sdl3Window? w = ByHandle(hwnd);
        if (w == null) return;
        SdlEvent e = default;
        e.Motion.Type = SdlEventType.MouseMotion;
        e.Motion.Timestamp = Sdl.SDL_GetTicksNS();
        e.Motion.WindowId = w.Id;
        e.Motion.X = x;
        e.Motion.Y = y;
        Sdl.SDL_PushEvent(&e);
    }

    internal static void PushPointerButton(nint hwnd, int x, int y, bool down)
    {
        Sdl3Window? w = ByHandle(hwnd);
        if (w == null) return;
        SdlEvent e = default;
        e.Button.Type = down ? SdlEventType.MouseButtonDown : SdlEventType.MouseButtonUp;
        e.Button.Timestamp = Sdl.SDL_GetTicksNS();
        e.Button.WindowId = w.Id;
        e.Button.Button = 1;
        e.Button.Down = down ? (byte)1 : (byte)0;
        e.Button.Clicks = 1;
        e.Button.X = x;
        e.Button.Y = y;
        Sdl.SDL_PushEvent(&e);
    }

    internal static void PushPointerLeft(nint hwnd)
    {
        Sdl3Window? w = ByHandle(hwnd);
        if (w == null) return;
        SdlEvent e = default;
        e.Type = SdlEventType.WindowMouseLeave;
        e.Timestamp = Sdl.SDL_GetTicksNS();
        e.WindowId = w.Id;
        Sdl.SDL_PushEvent(&e);
    }

    private static Sdl3Window? ByHandle(nint hwnd)
    {
        foreach (Sdl3Window w in s_windows.Values)
            if (w._hwnd == hwnd) return w;
        return null;
    }

    public bool ShowWindowMenu(float x, float y)
    {
        float toWindow = WindowUnitsPerLogical;
        return Sdl.SDL_ShowWindowSystemMenu(_window, (int)((x + Offset) * toWindow), (int)((y + Offset) * toWindow)) != 0;
    }

    // Window units (what SDL's hit test and system menu take) per logical px: 1 where windows are sized in logical
    // units (Wayland, macOS), the scale where they are in pixels (X11, Windows).
    private float WindowUnitsPerLogical => MathF.Abs(Sdl.SDL_GetWindowPixelDensity(_window) - 1) < 0.01f ? Scale : 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static int HitTest(nint window, SdlPoint* point, void* data)
    {
        const int Normal = 0, TopLeft = 2, Top = 3, TopRight = 4, Right = 5, BottomRight = 6, Bottom = 7, BottomLeft = 8, Left = 9;
        if (!s_windows.TryGetValue((uint)(nint)data, out Sdl3Window? self) || !self._resizable) return Normal;
        if ((Sdl.SDL_GetWindowFlags(window) & (Sdl.WindowMaximized | Sdl.WindowFullscreen)) != 0) return Normal;
        int w, h;
        Sdl.SDL_GetWindowSize(window, &w, &h);
        float unit = self.WindowUnitsPerLogical, border = ResizeBorder * unit, corner = ResizeCorner * unit;
        float x = point->X, y = point->Y;
        if (self._margin > 0)
            return s_style.EdgeAt(x / unit - self.Offset, y / unit - self.Offset, w / unit - 2 * self.Offset, h / unit - 2 * self.Offset) switch
            {
                FrameEdge.TopLeft => TopLeft, FrameEdge.Top => Top, FrameEdge.TopRight => TopRight, FrameEdge.Right => Right,
                FrameEdge.BottomRight => BottomRight, FrameEdge.Bottom => Bottom, FrameEdge.BottomLeft => BottomLeft,
                FrameEdge.Left => Left, _ => Normal,
            };
        bool left = x < border, right = x >= w - border, top = y < border, bottom = y >= h - border;
        bool nearLeft = x < corner, nearRight = x >= w - corner, nearTop = y < corner, nearBottom = y >= h - corner;
        if ((top && nearLeft) || (left && nearTop)) return TopLeft;
        if ((top && nearRight) || (right && nearTop)) return TopRight;
        if ((bottom && nearLeft) || (left && nearBottom)) return BottomLeft;
        if ((bottom && nearRight) || (right && nearBottom)) return BottomRight;
        return top ? Top : bottom ? Bottom : left ? Left : right ? Right : Normal;
    }

    internal nint Handle => _window;

    /// <summary>
    /// Thread-safe: queues a <see cref="PlatformEventKind.PresentationChanged"/> event, waking
    /// <see cref="WaitEvent"/>. Used by the render thread; allocation-free.
    /// </summary>
    public void Wake()
    {
        if (_wakeType == 0) return;
        SdlEvent e = default;
        e.Type = _wakeType;
        e.Timestamp = Sdl.SDL_GetTicksNS();
        e.WindowId = Id;
        Sdl.SDL_PushEvent(&e);
    }

    /// <summary>
    /// Thread-safe: queues a <see cref="PlatformEventKind.Wake"/> event, waking <see cref="WaitEvent"/>
    /// with nothing else to do. Allocation-free.
    /// </summary>
    public void WakePlain()
    {
        if (_wakeType == 0) return;
        SdlEvent e = default;
        e.Type = _wakeType + 1;
        e.Timestamp = Sdl.SDL_GetTicksNS();
        e.WindowId = Id;
        Sdl.SDL_PushEvent(&e);
    }

    /// <summary>The window's top-left in screen coordinates (0, 0 where the platform doesn't say, as on Wayland).</summary>
    public (int X, int Y) Position
    {
        get
        {
            int x = 0, y = 0;
            Sdl.SDL_GetWindowPosition(_window, &x, &y);
            return (x, y);
        }
    }

    public static int SdlVersion
    {
        get { Sdl.EnsureResolver(); return Sdl.SDL_GetVersion(); }
    }

    public void Show()
    {
        Sdl.SDL_ShowWindow(_window);
        if (!_ownShadow || _toplevel != 0) return;
        // SDL makes the xdg_toplevel when the window is first shown, and has taken its first configure by now.
        uint props = Sdl.SDL_GetWindowProperties(_window);
        nint toplevel = GetPointer(props, "SDL.window.wayland.xdg_toplevel");
        if (GetPointer(props, "SDL.window.wayland.libdecor_frame") == 0 && WindowMove.HookToplevel(toplevel, this))
        {
            _toplevel = toplevel;
            nint xdgSurface = GetPointer(props, "SDL.window.wayland.xdg_surface");
            if (WindowMove.HookSurface(xdgSurface, this)) XdgSurface = xdgSurface;
            if ((Sdl.SDL_GetWindowFlags(_window) & (Sdl.WindowMaximized | Sdl.WindowFullscreen)) != 0) _margin = 0;
            UpdateFrame();
            if (_minW > 0) SetMinimumSize(_minW, _minH);
            return;
        }
        // Not SDL's own xdg_toplevel, or a libwayland we don't know: no margin, no shadow.
        Console.Error.WriteLine("[gpu-cs] the window's own frame has no shadow here (its configures can't be read)");
        int w, h, m = (int)_margin;
        Sdl.SDL_GetWindowSize(_window, &w, &h);
        _margin = 0;
        if (_minW > 0) SetMinimumSize(_minW, _minH);
        Sdl.SDL_SetWindowSize(_window, w - 2 * m, h - 2 * m);
    }

    public void SetTitle(string title)
    {
        fixed (byte* t = Utf8(title)) Sdl.SDL_SetWindowTitle(_window, t);
    }

    /// <summary>The OS's light or dark preference (Unknown where it reports none).</summary>
    public static GpuCs.UI.SystemTheme SystemTheme => Sdl.SDL_GetSystemTheme() switch
    {
        1 => GpuCs.UI.SystemTheme.Light,
        2 => GpuCs.UI.SystemTheme.Dark,
        _ => GpuCs.UI.SystemTheme.Unknown,
    };

    /// <summary>Physical pixels per logical pixel (includes the user's display scaling setting).</summary>
    public float Scale
    {
        get
        {
            float s = Sdl.SDL_GetWindowDisplayScale(_window);
            return s > 0 ? s : 1;
        }
    }

    public (int Width, int Height) PixelSize
    {
        get
        {
            int w, h, inset = Inset;
            Sdl.SDL_GetWindowSizeInPixels(_window, &w, &h);
            return (Math.Max(0, w - 2 * inset), Math.Max(0, h - 2 * inset));
        }
    }

    /// <summary>SDL's id of the display the window is on (on Wayland, the primary one's until the window is shown on one).</summary>
    public uint DisplayId => Sdl.SDL_GetDisplayForWindow(_window);

    /// <summary>Name of the display the window is on (on Wayland, the primary one until the window is shown on one).</summary>
    public string DisplayName => Marshal.PtrToStringUTF8((nint)Sdl.SDL_GetDisplayName(Sdl.SDL_GetDisplayForWindow(_window))) ?? "?";

    /// <summary>Refresh rate of the display the window is on, or 0 if unknown (on Wayland, the primary display's until the window is shown on one).</summary>
    public float RefreshRate
    {
        get
        {
            SdlDisplayMode* mode = Sdl.SDL_GetCurrentDisplayMode(Sdl.SDL_GetDisplayForWindow(_window));
            return mode == null ? 0 : mode->RefreshRate;
        }
    }

    /// <summary>Returns the OS handles needed to create a GPU surface. Call on the main thread.</summary>
    public NativeSurface GetNativeSurface()
    {
        uint props = Sdl.SDL_GetWindowProperties(_window);
        if (OperatingSystem.IsWindows())
        {
            return new NativeSurface(NativeSurfaceKind.Win32,
                GetPointer(props, "SDL.window.win32.instance"), GetPointer(props, "SDL.window.win32.hwnd"));
        }
        if (OperatingSystem.IsMacOS())
        {
            if (_metalView == 0) _metalView = Sdl.SDL_Metal_CreateView(_window);
            return new NativeSurface(NativeSurfaceKind.MetalLayer, 0, Sdl.SDL_Metal_GetLayer(_metalView));
        }
        nint wlDisplay = GetPointer(props, "SDL.window.wayland.display");
        nint wlSurface = GetPointer(props, "SDL.window.wayland.surface");
        if (wlDisplay != 0 && wlSurface != 0) return new NativeSurface(NativeSurfaceKind.Wayland, wlDisplay, wlSurface);

        nint xDisplay = GetPointer(props, "SDL.window.x11.display");
        long xWindow;
        fixed (byte* n = Utf8("SDL.window.x11.window")) xWindow = Sdl.SDL_GetNumberProperty(props, n, 0);
        if (xDisplay != 0 && xWindow != 0) return new NativeSurface(NativeSurfaceKind.Xlib, xDisplay, (nint)xWindow);

        throw new PlatformNotSupportedException($"No supported native surface for SDL video driver '{VideoDriver}'.");
    }

    /// <summary>
    /// Blocks until at least one event (of any window) arrives, or the timeout elapses, then translates it.
    /// Returns false on timeout. Use a negative timeout to wait forever: zero CPU while idle.
    /// </summary>
    public bool WaitEvent(out PlatformEvent ev, int timeoutMs = -1) => WaitAny(out ev, timeoutMs);

    /// <summary>The next pending event of any window, if there is one.</summary>
    public bool PollEvent(out PlatformEvent ev) => PollAny(out ev);

    /// <inheritdoc cref="WaitEvent"/>
    public static bool WaitAny(out PlatformEvent ev, int timeoutMs = -1)
    {
        if (TakePending(out ev)) return true;
        SdlEvent e;
        if (Sdl.SDL_WaitEventTimeout(&e, timeoutMs) == 0)
        {
            ev = default;
            return false;
        }
        WindowMove.Drain();
        ev = Route(in e);
        return true;
    }

    /// <inheritdoc cref="PollEvent"/>
    public static bool PollAny(out PlatformEvent ev)
    {
        if (TakePending(out ev)) return true;
        SdlEvent e;
        if (Sdl.SDL_PollEvent(&e) == 0)
        {
            ev = default;
            return false;
        }
        WindowMove.Drain();
        ev = Route(in e);
        return true;
    }

    private static bool TakePending(out PlatformEvent ev)
    {
        ev = default;
        if (s_pending == null) return false;
        if (s_pending.TakePendingText(out ev))
        {
            ev.WindowId = s_pending.Id;
            if (s_pending._pendingLength == 0) s_pending = null;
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

    private static PlatformEvent Route(in SdlEvent e)
    {
        Sdl3Window? w = null;
        if (HasWindowId(e.Type))
        {
            // An event for a window already closed is dropped.
            if (!s_windows.TryGetValue(e.WindowId, out w)) return default;
        }
        else
        {
            foreach (Sdl3Window any in s_windows.Values) { w = any; break; }
            if (w == null) return e.Type == SdlEventType.Quit ? new PlatformEvent { Kind = PlatformEventKind.Quit } : default;
        }
        PlatformEvent ev = w.Translate(in e);
        ev.WindowId = HasWindowId(e.Type) ? w.Id : 0;
        if (w._pendingLength > 0) s_pending = w;
        return ev;
    }

    // Text input ----------------------------------------------------------------------------------

    private char[] _text = new char[256];       // decoded text of the current SDL text event
    private int _pendingOffset, _pendingLength; // committed text still to hand out (beyond one event's inline capacity)
    private long _pendingTimestamp;
    private byte[] _utf8 = new byte[256];

    private PlatformEventKind _pendingKind = PlatformEventKind.TextInput;

    private bool TakePendingText(out PlatformEvent ev)
    {
        ev = default;
        if (_pendingLength == 0) return false;
        ev.Kind = _pendingKind;
        ev.Timestamp = _pendingTimestamp;
        int n = ev.SetText(_text.AsSpan(_pendingOffset, _pendingLength));
        _pendingOffset += n;
        _pendingLength -= n;
        ev.Continued = _pendingLength > 0 && _pendingKind != PlatformEventKind.TextInput;
        return true;
    }

    private int Decode(byte* utf8)
    {
        if (utf8 == null) return 0;
        ReadOnlySpan<byte> bytes = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(utf8);
        int needed = System.Text.Encoding.UTF8.GetMaxCharCount(bytes.Length);
        if (_text.Length < needed) _text = new char[Math.Max(_text.Length * 2, needed)];
        return System.Text.Encoding.UTF8.GetChars(bytes, _text);
    }

    public void StartTextInput() => Sdl.SDL_StartTextInput(_window);

    public void StopTextInput() => Sdl.SDL_StopTextInput(_window);

    // SDL's system cursors, made on first use (SDL_SystemCursor: 0 default, 1 text, 2 wait, 3 crosshair, 4 progress,
    // 5 nwse-resize, 6 nesw-resize, 7 ew-resize, 8 ns-resize, 9 move, 10 not-allowed, 11 pointer). SDL has no open or
    // closed hand: Grab shows the pointing hand and Grabbing the move arrows.
    private static readonly nint[] s_cursors = new nint[(int)PointerCursor.Progress + 1];
    private static PointerCursor s_cursor;

    public void SetCursor(PointerCursor cursor)
    {
        if (cursor == s_cursor || (uint)cursor >= (uint)s_cursors.Length) return;
        int i = (int)cursor;
        if (s_cursors[i] == 0) s_cursors[i] = Sdl.SDL_CreateSystemCursor(cursor switch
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
        if (s_cursors[i] != 0 && Sdl.SDL_SetCursor(s_cursors[i]) != 0) s_cursor = cursor;
    }

    public void SetTextInputArea(RectF area, float caretX)
    {
        // Logical px → window coordinates (what SDL positions in).
        float toWindow = Scale / MathF.Max(0.01f, Sdl.SDL_GetWindowPixelDensity(_window));
        var rect = new SdlRect
        {
            X = (int)MathF.Floor((area.X + Offset) * toWindow), Y = (int)MathF.Floor((area.Y + Offset) * toWindow),
            W = (int)MathF.Ceiling(area.Width * toWindow), H = (int)MathF.Ceiling(area.Height * toWindow),
        };
        Sdl.SDL_SetTextInputArea(_window, &rect, (int)MathF.Round(caretX * toWindow));
    }

    public void SetClipboardText(ReadOnlySpan<char> text)
    {
        int needed = System.Text.Encoding.UTF8.GetMaxByteCount(text.Length) + 1;
        if (_utf8.Length < needed) _utf8 = new byte[Math.Max(_utf8.Length * 2, needed)];
        int n = System.Text.Encoding.UTF8.GetBytes(text, _utf8);
        _utf8[n] = 0;
        fixed (byte* p = _utf8) Sdl.SDL_SetClipboardText(p);
    }

    public void SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html)
    {
        if (html.IsEmpty) SetClipboardText(text);
        else SdlClipboard.Set(text, html);
    }

    public int GetClipboardHtml(ref char[] buffer) => SdlClipboard.GetHtml(ref buffer);

    public int GetClipboardText(ref char[] buffer)
    {
        byte* p = Sdl.SDL_GetClipboardText();
        if (p == null) return 0;
        try
        {
            ReadOnlySpan<byte> bytes = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(p);
            int needed = System.Text.Encoding.UTF8.GetMaxCharCount(bytes.Length);
            if (buffer.Length < needed) buffer = new char[Math.Max(buffer.Length * 2, needed)];
            return System.Text.Encoding.UTF8.GetChars(bytes, buffer);
        }
        finally
        {
            Sdl.SDL_free(p);
        }
    }

    /// <summary>Logical pixels scrolled per wheel notch.</summary>
    public const float WheelLineHeight = 48;

    private static KeyModifiers TranslateMods(ushort mod)
    {
        KeyModifiers m = 0;
        if ((mod & 0x0003) != 0) m |= KeyModifiers.Shift;
        if ((mod & 0x00C0) != 0) m |= KeyModifiers.Ctrl;
        if ((mod & 0x0300) != 0) m |= KeyModifiers.Alt;
        if ((mod & 0x0C00) != 0) m |= KeyModifiers.Meta;
        return m;
    }

    private PlatformEvent Translate(in SdlEvent e)
    {
        var ev = new PlatformEvent { Timestamp = ToStopwatch(e.Timestamp) };
        // SDL reports pointer positions in window coordinates. Convert to logical pixels:
        // window coords × pixel density = physical px; ÷ display scale = logical px.
        float toLogical = Sdl.SDL_GetWindowPixelDensity(_window) / Scale, offset = Offset;
        if (e.Type == _wakeType && _wakeType != 0)
        {
            ev.Kind = PlatformEventKind.PresentationChanged;
            return ev;
        }
        if (e.Type == _wakeType + 1 && _wakeType != 0)
        {
            ev.Kind = PlatformEventKind.Wake;
            return ev;
        }
        if (GpuCs.Diagnostics.ResizeTrace.Enabled && e.Type >= 0x200 && e.Type < 0x300)
        {
            (int tw, int th) = PixelSize;
            GpuCs.Diagnostics.ResizeTrace.Log("main", $"SDL window event 0x{e.Type:X3} pixels {tw}x{th}");
        }
        switch (e.Type)
        {
            case SdlEventType.Quit:
                ev.Kind = PlatformEventKind.Quit;
                break;
            case SdlEventType.WindowCloseRequested:
                ev.Kind = PlatformEventKind.CloseRequested;
                break;
            case SdlEventType.WindowResized:
            case SdlEventType.WindowPixelSizeChanged:
            case SdlEventType.WindowDisplayScaleChanged:
            case SdlEventType.WindowShown:
            case SdlEventType.WindowRestored:
            case SdlEventType.WindowExposed:
            {
                UpdateFrame();
                (int w, int h) = PixelSize;
                float scale = Scale;
                int inset = Inset;
                if (w == _lastPixelW && h == _lastPixelH && scale == _lastScale && inset == _lastInset && e.Type != SdlEventType.WindowShown)
                {
                    // Exposed at an unchanged size still needs a frame: during an interactive resize SDL's
                    // Wayland backend sends it once per new configure and only acks (and reports the new
                    // size) at the next frame callback, which our present triggers. No present, no resize.
                    ev.Kind = e.Type switch
                    {
                        SdlEventType.WindowExposed => PlatformEventKind.Exposed,
                        SdlEventType.WindowRestored => PlatformEventKind.Shown,
                        _ => PlatformEventKind.None,
                    };
                    ev.Width = w;
                    ev.Height = h;
                    ev.Scale = scale;
                    ev.Inset = inset;
                    break;
                }
                (_lastPixelW, _lastPixelH, _lastScale, _lastInset) = (w, h, scale, inset);
                _density = Sdl.SDL_GetWindowPixelDensity(_window);
                ReassertViewport();
                ev.Kind = PlatformEventKind.Resized;
                ev.Width = w;
                ev.Height = h;
                ev.Scale = scale;
                ev.Inset = inset;
                break;
            }
            case SdlEventType.WindowDisplayChanged:
                ev.Kind = PlatformEventKind.DisplayChanged;
                break;
            case SdlEventType.SystemThemeChanged:
                ev.Kind = PlatformEventKind.SystemThemeChanged;
                ev.SystemTheme = SystemTheme;
                break;
            case SdlEventType.WindowMaximized:
                UpdateFrame();
                ev.Kind = PlatformEventKind.WindowStateChanged; // the host compares and tells the app
                break;
            case SdlEventType.WindowFocusGained:
                ev.Kind = PlatformEventKind.Activated;
                break;
            case SdlEventType.WindowFocusLost:
                ev.Kind = PlatformEventKind.Deactivated;
                break;
            case SdlEventType.WindowHidden:
            case SdlEventType.WindowMinimized:
                ev.Kind = PlatformEventKind.Hidden;
                break;
            case SdlEventType.WindowMouseLeave:
                ev.Kind = PlatformEventKind.PointerLeave;
                break;
            case SdlEventType.MouseMotion:
                ev.Kind = PlatformEventKind.PointerMove;
                ev.X = e.Motion.X * toLogical - offset;
                ev.Y = e.Motion.Y * toLogical - offset;
                ev.Modifiers = TranslateMods(Sdl.SDL_GetModState());
                break;
            case SdlEventType.MouseButtonDown:
            case SdlEventType.MouseButtonUp:
                ev.Kind = e.Type == SdlEventType.MouseButtonDown ? PlatformEventKind.PointerDown : PlatformEventKind.PointerUp;
                ev.Button = e.Button.Button switch { 1 => PointerButton.Left, 2 => PointerButton.Middle, 3 => PointerButton.Right, _ => PointerButton.None };
                ev.X = e.Button.X * toLogical - offset;
                ev.Y = e.Button.Y * toLogical - offset;
                ev.Clicks = e.Button.Clicks;
                ev.Modifiers = TranslateMods(Sdl.SDL_GetModState()); // Ctrl+click picks a row, Shift+click a range
                break;
            case SdlEventType.TextInput:
            {
                int length = Decode(e.TextInput.Text);
                ev.Kind = PlatformEventKind.TextInput;
                int n = ev.SetText(_text.AsSpan(0, length));
                // The rest follows as further TextInput events, before SDL's next event.
                _pendingKind = PlatformEventKind.TextInput;
                _pendingOffset = n;
                _pendingLength = length - n;
                _pendingTimestamp = ev.Timestamp;
                break;
            }
            case SdlEventType.TextEditing:
            {
                int length = Decode(e.Edit.Text);
                ev.Kind = PlatformEventKind.TextEditing;
                ev.SetText(_text.AsSpan(0, length)); // a composition longer than MaxText shows truncated
                // SDL counts the cursor in code points; we index UTF-16.
                int cursor = -1;
                if (e.Edit.Start >= 0)
                {
                    cursor = 0;
                    for (int cp = 0; cp < e.Edit.Start && cursor < ev.TextLength; cp++)
                        cursor += char.IsHighSurrogate(_text[cursor]) && cursor + 1 < ev.TextLength ? 2 : 1;
                }
                ev.EditCursor = cursor;
                break;
            }
            case SdlEventType.KeyDown:
            case SdlEventType.KeyUp:
                ev.Kind = e.Type == SdlEventType.KeyDown ? PlatformEventKind.KeyDown : PlatformEventKind.KeyUp;
                ev.Key = (int)e.Key.Key;
                ev.Repeat = e.Key.Repeat != 0;
                ev.Modifiers = TranslateMods(e.Key.Mod);
                break;
            case SdlEventType.MouseWheel:
            {
                // One notch = WheelLineHeight logical px; trackpads deliver fractional notches.
                float flip = e.Wheel.Direction == 1 ? -1 : 1;
                ev.Kind = PlatformEventKind.Wheel;
                ev.X = e.Wheel.MouseX * toLogical - offset;
                ev.Y = e.Wheel.MouseY * toLogical - offset;
                ev.DeltaX = e.Wheel.X * flip * WheelLineHeight;
                ev.DeltaY = -e.Wheel.Y * flip * WheelLineHeight;
                ev.Modifiers = TranslateMods(Sdl.SDL_GetModState());
                break;
            }
            case SdlEventType.DropBegin:
                ev.Kind = PlatformEventKind.DropBegin;
                break;
            case SdlEventType.DropPosition:
                ev.Kind = PlatformEventKind.DropPosition;
                ev.X = e.Drop.X * toLogical - offset;
                ev.Y = e.Drop.Y * toLogical - offset;
                break;
            case SdlEventType.DropComplete:
                ev.Kind = PlatformEventKind.DropComplete;
                ev.X = e.Drop.X * toLogical - offset;
                ev.Y = e.Drop.Y * toLogical - offset;
                break;
            case SdlEventType.DropFile:
            case SdlEventType.DropText:
            {
                // A path or text of any length: handed out MaxText characters at a time, Continued on all but the last.
                int length = Decode(e.Drop.Data);
                ev.Kind = e.Type == SdlEventType.DropFile ? PlatformEventKind.DropFile : PlatformEventKind.DropText;
                ev.X = e.Drop.X * toLogical - offset;
                ev.Y = e.Drop.Y * toLogical - offset;
                int n = ev.SetText(_text.AsSpan(0, length));
                _pendingKind = ev.Kind;
                _pendingOffset = n;
                _pendingLength = length - n;
                _pendingTimestamp = ev.Timestamp;
                ev.Continued = _pendingLength > 0;
                break;
            }
            default:
                ev.Kind = PlatformEventKind.None;
                break;
        }
        return ev;
    }

    private long ToStopwatch(ulong sdlNs)
    {
        if (sdlNs == 0) return Stopwatch.GetTimestamp();
        ulong nowNs = Sdl.SDL_GetTicksNS();
        double ageNs = nowNs > sdlNs ? nowNs - sdlNs : 0;
        return Stopwatch.GetTimestamp() - (long)(ageNs * _nsToStopwatch);
    }

    private static nint GetPointer(uint props, string name)
    {
        fixed (byte* n = Utf8(name)) return Sdl.SDL_GetPointerProperty(props, n, 0);
    }

    private static void SetHint(string name, string value)
    {
        fixed (byte* n = Utf8(name))
        fixed (byte* v = Utf8(value))
            Sdl.SDL_SetHint(n, v);
    }

    private static byte[] Utf8(string s)
    {
        int len = System.Text.Encoding.UTF8.GetByteCount(s);
        byte[] bytes = new byte[len + 1];
        System.Text.Encoding.UTF8.GetBytes(s, bytes);
        return bytes;
    }

    public void Dispose()
    {
        if (_window == 0) return;
        if (_metalView != 0) { Sdl.SDL_Metal_DestroyView(_metalView); _metalView = 0; }
        s_windows.Remove(Id);
        if (_toplevel != 0) { WindowMove.Unhook(_toplevel); _toplevel = 0; }
        if (s_pending == this) s_pending = null;
        lock (_frameLock) _waylandViewport = 0;
        Sdl.SDL_DestroyWindow(_window);
        _window = 0;
        if (--s_initCount == 0)
        {
            for (int i = 0; i < s_cursors.Length; i++)
                if (s_cursors[i] != 0) { Sdl.SDL_DestroyCursor(s_cursors[i]); s_cursors[i] = 0; }
            s_cursor = PointerCursor.Default;
            Sdl.SDL_Quit();
            s_wakeType = 0;
        }
    }
}
