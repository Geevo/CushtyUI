using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GpuCs.Platform.Sdl3;

/// <summary>
/// An SDL3 desktop window. Must be created, pumped and disposed on the process main thread
/// (an SDL/OS requirement). It exposes only platform-neutral types to the rest of the framework.
/// </summary>
public sealed unsafe class Sdl3Window : IDisposable, ITextInputHost
{
    private nint _window;
    private nint _metalView;
    private int _lastPixelW, _lastPixelH;
    private float _lastScale;
    private readonly double _nsToStopwatch = Stopwatch.Frequency / 1e9;

    public string VideoDriver { get; }

    public Sdl3Window(string title, int width, int height)
    {
        Sdl.EnsureResolver();
        // Let the window manager compositor stay in charge on X11; keep the screensaver policy default.
        SetHint("SDL_VIDEO_X11_NET_WM_BYPASS_COMPOSITOR", "0");
        // We draw the composition (preedit) ourselves at the caret; the IME draws only its candidate list.
        SetHint("SDL_IME_IMPLEMENTED_UI", "composition");
        if (Sdl.SDL_Init(Sdl.InitVideo) == 0) throw new InvalidOperationException("SDL_Init failed: " + Sdl.GetError());

        VideoDriver = Marshal.PtrToStringUTF8((nint)Sdl.SDL_GetCurrentVideoDriver()) ?? "?";
        ulong flags = Sdl.WindowResizable | Sdl.WindowHighPixelDensity | Sdl.WindowHidden;
        if (OperatingSystem.IsMacOS()) flags |= 0x20000000; // SDL_WINDOW_METAL
        fixed (byte* t = Utf8(title))
        {
            _window = Sdl.SDL_CreateWindow(t, width, height, flags);
        }
        if (_window == 0) throw new InvalidOperationException("SDL_CreateWindow failed: " + Sdl.GetError());
        // The size asked for is logical. Where window units are physical pixels (X11, Windows) the
        // pixel density is 1 even on a scaled display, so scale the window up to keep its logical size;
        // otherwise a 900x640 window at 200% gave a 450x320 layout. (Wayland and macOS report a density
        // equal to the scale and size windows in logical units already.)
        float scale = Scale, density = Sdl.SDL_GetWindowPixelDensity(_window);
        if (scale != 1 && MathF.Abs(density - 1) < 0.01f)
            Sdl.SDL_SetWindowSize(_window, (int)MathF.Round(width * scale), (int)MathF.Round(height * scale));
        _wakeType = Sdl.SDL_RegisterEvents(2); // presentation changed, plain wake
    }

    private readonly uint _wakeType;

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

    public void Show() => Sdl.SDL_ShowWindow(_window);

    public void SetTitle(string title)
    {
        fixed (byte* t = Utf8(title)) Sdl.SDL_SetWindowTitle(_window, t);
    }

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
            int w, h;
            Sdl.SDL_GetWindowSizeInPixels(_window, &w, &h);
            return (w, h);
        }
    }

    /// <summary>Refresh rate of the display the window is on, or 0 if unknown.</summary>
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
    /// Blocks until at least one event arrives (or the timeout elapses), then translates it.
    /// Returns false on timeout. Use a negative timeout to wait forever: zero CPU while idle.
    /// </summary>
    public bool WaitEvent(out PlatformEvent ev, int timeoutMs = -1)
    {
        if (TakePendingText(out ev)) return true;
        SdlEvent e;
        if (Sdl.SDL_WaitEventTimeout(&e, timeoutMs) == 0)
        {
            ev = default;
            return false;
        }
        ev = Translate(in e);
        return true;
    }

    public bool PollEvent(out PlatformEvent ev)
    {
        if (TakePendingText(out ev)) return true;
        SdlEvent e;
        if (Sdl.SDL_PollEvent(&e) == 0)
        {
            ev = default;
            return false;
        }
        ev = Translate(in e);
        return true;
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

    public void SetTextInputArea(RectF area, float caretX)
    {
        // Logical px → window coordinates (what SDL positions in).
        float toWindow = Scale / MathF.Max(0.01f, Sdl.SDL_GetWindowPixelDensity(_window));
        var rect = new SdlRect
        {
            X = (int)MathF.Floor(area.X * toWindow), Y = (int)MathF.Floor(area.Y * toWindow),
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
        float toLogical = Sdl.SDL_GetWindowPixelDensity(_window) / Scale;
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
                (int w, int h) = PixelSize;
                float scale = Scale;
                if (w == _lastPixelW && h == _lastPixelH && scale == _lastScale && e.Type != SdlEventType.WindowShown)
                {
                    // Exposed at an unchanged size still needs a frame: during an interactive resize SDL's
                    // Wayland backend sends it once per new configure and only acks (and reports the new
                    // size) at the next frame callback, which our present triggers. No present, no resize.
                    ev.Kind = e.Type == SdlEventType.WindowExposed ? PlatformEventKind.Exposed : PlatformEventKind.None;
                    ev.Width = w;
                    ev.Height = h;
                    ev.Scale = scale;
                    break;
                }
                (_lastPixelW, _lastPixelH, _lastScale) = (w, h, scale);
                ev.Kind = PlatformEventKind.Resized;
                ev.Width = w;
                ev.Height = h;
                ev.Scale = scale;
                break;
            }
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
                ev.X = e.Motion.X * toLogical;
                ev.Y = e.Motion.Y * toLogical;
                break;
            case SdlEventType.MouseButtonDown:
            case SdlEventType.MouseButtonUp:
                ev.Kind = e.Type == SdlEventType.MouseButtonDown ? PlatformEventKind.PointerDown : PlatformEventKind.PointerUp;
                ev.Button = e.Button.Button switch { 1 => PointerButton.Left, 2 => PointerButton.Middle, 3 => PointerButton.Right, _ => PointerButton.None };
                ev.X = e.Button.X * toLogical;
                ev.Y = e.Button.Y * toLogical;
                ev.Clicks = e.Button.Clicks;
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
                ev.X = e.Wheel.MouseX * toLogical;
                ev.Y = e.Wheel.MouseY * toLogical;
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
                ev.X = e.Drop.X * toLogical;
                ev.Y = e.Drop.Y * toLogical;
                break;
            case SdlEventType.DropComplete:
                ev.Kind = PlatformEventKind.DropComplete;
                ev.X = e.Drop.X * toLogical;
                ev.Y = e.Drop.Y * toLogical;
                break;
            case SdlEventType.DropFile:
            case SdlEventType.DropText:
            {
                // A path or text of any length: handed out MaxText characters at a time, Continued on all but the last.
                int length = Decode(e.Drop.Data);
                ev.Kind = e.Type == SdlEventType.DropFile ? PlatformEventKind.DropFile : PlatformEventKind.DropText;
                ev.X = e.Drop.X * toLogical;
                ev.Y = e.Drop.Y * toLogical;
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
        if (_metalView != 0) { Sdl.SDL_Metal_DestroyView(_metalView); _metalView = 0; }
        if (_window != 0) { Sdl.SDL_DestroyWindow(_window); _window = 0; }
        Sdl.SDL_Quit();
    }
}
