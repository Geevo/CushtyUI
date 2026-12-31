using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Win32;

/// <summary>
/// A desktop window of CushtyUI's own on Windows, on user32 with nothing in between. Made, pumped and disposed on the
/// thread that runs the app (a single-threaded apartment, for drag and drop). Its window procedure turns messages into
/// <see cref="PlatformEvent"/>s on one queue for every window, which <see cref="WaitAny"/> and <see cref="PollAny"/>
/// hand out, stamped with the window's <see cref="Id"/>.
/// <para>Sizes are physical pixels, as the process is per-monitor DPI aware: the scale is the monitor's DPI over 96,
/// and the app's logical pixels are pixels over it. A window opened at 900 by 640 is 900 by 640 logical px.</para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed unsafe partial class Win32Window : IPlatformWindow, IWindowsFrameOwner
{
    /// <inheritdoc/>
    IWebViewHost? IWindowControls.WebViews => Win32WebViews.Of(this);

    // winuser.h, named in words: styles (WS_), messages (WM_), show commands (SW_) and the rest.
    private const uint StyleOverlapped = 0x00CF0000; // WS_OVERLAPPEDWINDOW
    private const uint StyleThickFrame = 0x00040000;
    private const uint StyleMaximizeBox = 0x00010000;
    private const uint StyleMinimizeBox = 0x00020000;
    private const uint StyleVisible = 0x10000000;
    private const uint StylePopup = 0x80000000;
    private const uint StyleClipChildren = 0x02000000;
    private const uint StyleClipSiblings = 0x04000000;
    private const uint ExtendedAppWindow = 0x00040000;
    private const uint ExtendedNoRedirectionBitmap = 0x00200000; // no surface of its own behind the frames
    private const int HideWindow = 0;
    private const int ShowNormal = 5;
    private const int ShowMaximized = 3;
    private const int ShowMinimize = 6;
    private const int ShowRestore = 9;
    private const uint SwpNoSize = 1, SwpNoMove = 2, SwpNoZOrder = 4, SwpNoActivate = 0x10;
    private const int OwnerIndex = -8; // GWLP_HWNDPARENT
    private const int StyleIndex = -16; // GWL_STYLE
    private const nint PerMonitorAwareV2 = -4; // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
    private const uint MonitorNearest = 2;
    private const uint ImmersiveDarkMode = 20; // DWMWA_USE_IMMERSIVE_DARK_MODE

    /// <summary>The first of our own messages (WM_APP).</summary>
    private const uint MessagePresentationChanged = 0x8001;
    private const uint MessageWake = 0x8002;

    private static readonly Dictionary<nint, Win32Window> OpenWindows = [];
    private static readonly Queue<PlatformEvent> Pending = new();
    private static readonly nint Instance = Win32.GetModuleHandleW(null);
    private static ushort s_class;
    private static uint s_nextId = 1;
    private static Win32Window? s_creating; // the window CreateWindowExW is making, until its handle is known
    private static int s_dispatching; // window procedures running on this thread: a pump inside one waits
    private static SystemTheme s_theme = ReadSystemTheme();
    private static ColorF? s_accent = ReadAccent();
    private static bool s_transparency = ReadTransparency();
    private static readonly double TicksPerMillisecond = Stopwatch.Frequency / 1000.0;

    private readonly nint _hwnd;
    private readonly bool _resizable;
    private readonly bool _maximized; // shown maximized
    private int _minWidth, _minHeight; // logical px
    private int _maxWidth, _maxHeight; // logical px, 0 for none
    private int _lastWidth, _lastHeight;
    private float _lastScale;
    private bool _minimized;
    private nint _monitor;
    private WindowBounds _restored;
    private Win32Window? _modalParent;
    private nint _icon;

    /// <inheritdoc/>
    public uint Id { get; }

    /// <inheritdoc/>
    public string VideoDriver => "windows";

    /// <inheritdoc/>
    public WindowFrame Frame { get; }

    /// <summary>Windows open now.</summary>
    public static int OpenCount => OpenWindows.Count;

    /// <summary>
    /// The app's identifier for the desktop, as "org.example.Viewer". Windows groups windows by executable, so it's
    /// kept only to be read back.
    /// </summary>
    public static string? AppId { get; set; }

    static Win32Window()
    {
        // Pixels, not a stretched bitmap, on every monitor: a window's scale is its monitor's.
        Win32.SetProcessDpiAwarenessContext(PerMonitorAwareV2);
        // The system's timer at 1 ms while the app runs, as SDL sets it: a sleep or a wait with a timeout (a spin
        // that gives way, Thread.Sleep(1)) ends within a millisecond, not at the next 15.6 ms tick.
        Win32.timeBeginPeriod(1);
    }

    /// <summary>
    /// Opens a window hidden, its client area <paramref name="placement"/>'s size in logical px at the scale of the
    /// monitor it opens on, and its top-left there if one is given; maximized as it's shown if asked. With
    /// <paramref name="desktopBlur"/>, made so that the desktop can show through its frames, where Windows has that.
    /// </summary>
    public Win32Window(
        string title,
        WindowBounds placement,
        bool resizable = true,
        WindowFrame frame = WindowFrame.System,
        bool maximized = false,
        bool systemPlaces = false,
        bool desktopBlur = false)
    {
        Frame = frame;
        _seeThrough = desktopBlur && BlursDesktop;
        _resizable = resizable;
        _maximized = maximized;
        Id = s_nextId++;
        RegisterClass();
        uint style = frame switch
        {
            WindowFrame.Custom => StylePopup | StyleClipChildren | StyleClipSiblings,
            // A bare popup, with a minimise box so the task bar's button minimises it.
            WindowFrame.None => StylePopup | StyleMinimizeBox | StyleClipChildren | StyleClipSiblings,
            _ => StyleOverlapped | StyleClipChildren | StyleClipSiblings,
        };
        if (!resizable && frame == WindowFrame.System)
        {
            style &= ~(StyleThickFrame | StyleMaximizeBox);
        }

        // Made where it will be, so that its scale is that monitor's from the first: there, or on the primary
        // monitor, where it's then centred.
        const int SystemDefault = unchecked((int)0x80000000); // CW_USEDEFAULT: Windows places it (it cascades)
        NativeRect work = PrimaryWorkArea();
        int x = placement.X ?? (systemPlaces ? SystemDefault : work.Left);
        int y = placement.Y ?? (systemPlaces ? SystemDefault : work.Top);
        s_creating = this;
        fixed (char* text = title)
        {
            uint extended = ExtendedAppWindow | (_seeThrough ? ExtendedNoRedirectionBitmap : 0);
            _hwnd = Win32.CreateWindowExW(
                extended, s_class, text, style, x, y, placement.Width, placement.Height,
                0, 0, Instance, 0);
        }

        s_creating = null;
        if (_hwnd == 0)
        {
            throw new InvalidOperationException($"CreateWindowExW failed: error {Marshal.GetLastPInvokeError()}");
        }

        OpenWindows[_hwnd] = this;
        Place(placement, style, systemPlaces);
        Win32DarkMenus.Allow(_hwnd);
        UseDarkTitleBar();
        Win32.RegisterTouchWindow(_hwnd, 0);
        Win32.WTSRegisterSessionNotification(_hwnd, 0); // the screen locked and unlocked, this session's only
        Win32.ImmAssociateContextEx(_hwnd, 0, 0); // no IME until a field takes text (StartTextInput)
        if (frame == WindowFrame.Custom)
        {
            // An overlapped window to the system, all of it the client area but the sizing border: DWM draws the
            // shadow, Windows snaps it and animates it.
            WindowsFrame.Apply(_hwnd, resizable, this);
        }
        else
        {
            // UI Automation's WM_GETOBJECT, and the app run from inside Windows' size loop.
            WindowsFrame.Attach(_hwnd, this);
        }

        _monitor = Win32.MonitorFromWindow(_hwnd, MonitorNearest);
        _restored = CurrentBounds();
        StartDrops();
    }

    private static void RegisterClass()
    {
        if (s_class != 0)
        {
            return;
        }

        fixed (char* name = "CushtyUI window")
        {
            var windowClass = new WindowClass
            {
                Size = (uint)sizeof(WindowClass),
                Procedure = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&WindowProcedure,
                Instance = Instance,
                Cursor = Win32.LoadCursorW(0, CursorArrow),
                ClassName = (nint)name,
            };
            s_class = Win32.RegisterClassExW(&windowClass);
        }

        if (s_class == 0)
        {
            throw new InvalidOperationException($"RegisterClassExW failed: error {Marshal.GetLastPInvokeError()}");
        }
    }

    // The client area at the logical size at the monitor's scale, where the placement puts it, or where Windows does.
    private void Place(WindowBounds placement, uint style, bool systemPlaces = false)
    {
        float scale = Scale;
        int clientWidth = (int)MathF.Round(placement.Width * scale);
        int clientHeight = (int)MathF.Round(placement.Height * scale);
        NativeRect rect = FrameAround(clientWidth, clientHeight, style);

        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        if (placement.X is int left && placement.Y is int top)
        {
            // The placement is the client area's top-left, as the bounds read back are.
            Win32.SetWindowPos(_hwnd, 0, left + rect.Left, top + rect.Top, width, height, SwpNoZOrder | SwpNoActivate);
        }
        else if (systemPlaces)
        {
            Win32.SetWindowPos(_hwnd, 0, 0, 0, width, height, SwpNoMove | SwpNoZOrder | SwpNoActivate);
        }
        else
        {
            // The client area centred in the primary monitor's work area, as SDL places a window.
            NativeRect work = PrimaryWorkArea();
            int clientLeft = work.Left + ((work.Right - work.Left - clientWidth) / 2);
            int clientTop = work.Top + ((work.Bottom - work.Top - clientHeight) / 2);
            Win32.SetWindowPos(
                _hwnd, 0, clientLeft + rect.Left, clientTop + rect.Top, width, height, SwpNoZOrder | SwpNoActivate);
        }
    }

    // The window's rectangle round a client area at (0, 0) of the size given: the system's frame, the sizing border
    // of a frame of the app's own, or nothing.
    private NativeRect FrameAround(int clientWidth, int clientHeight, uint style)
    {
        var rect = new NativeRect { Right = clientWidth, Bottom = clientHeight };
        if (Frame == WindowFrame.System)
        {
            Win32.AdjustWindowRectExForDpi(&rect, style, 0, ExtendedAppWindow, Win32.GetDpiForWindow(_hwnd));
            return rect;
        }

        (int side, int bottom) = WindowsFrame.Border(_hwnd);
        return new NativeRect { Left = -side, Top = 0, Right = clientWidth + side, Bottom = clientHeight + bottom };
    }

    private static NativeRect PrimaryWorkArea()
    {
        const uint DefaultToPrimary = 1; // MONITOR_DEFAULTTOPRIMARY
        var info = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
        Win32.GetMonitorInfoW(Win32.MonitorFromPoint(default, DefaultToPrimary), &info);
        return info.Work;
    }

    /// <summary>The window's handle.</summary>
    public nint NativeHandle => _hwnd;

    /// <inheritdoc/>
    public int Inset => 0;

    /// <inheritdoc/>
    public float Scale
    {
        get
        {
            uint dpi = Win32.GetDpiForWindow(_hwnd);
            return dpi == 0 ? 1 : dpi / 96f;
        }
    }

    /// <inheritdoc/>
    public (int Width, int Height) PixelSize
    {
        get
        {
            NativeRect client;
            Win32.GetClientRect(_hwnd, &client);
            return (Math.Max(0, client.Right), Math.Max(0, client.Bottom));
        }
    }

    /// <inheritdoc/>
    public (int X, int Y) Position
    {
        get
        {
            NativePoint origin = default;
            Win32.ClientToScreen(_hwnd, &origin);
            return (origin.X, origin.Y);
        }
    }

    /// <inheritdoc/>
    public bool DrawsOnlyOnceShown => false;

    /// <inheritdoc/>
    public bool IsShown { get; private set; }

    /// <inheritdoc/>
    public bool IsMaximized => !_fullScreen && Win32.IsZoomed(_hwnd) != 0;

    /// <inheritdoc/>
    public WindowBounds RestoredBounds => IsRestored ? CurrentBounds() : _restored;

    private bool IsRestored => !_fullScreen && Win32.IsZoomed(_hwnd) == 0 && Win32.IsIconic(_hwnd) == 0;

    // The client area's top-left on the screen and its size in logical px.
    private WindowBounds CurrentBounds()
    {
        (int width, int height) = PixelSize;
        (int x, int y) = Position;
        float scale = Scale;
        return new WindowBounds(x, y, (int)MathF.Round(width / scale), (int)MathF.Round(height / scale));
    }

    /// <inheritdoc/>
    public IFileDialogHost FileDialogs => _fileDialogs ??= new Win32FileDialogs(_hwnd);

    private Win32FileDialogs? _fileDialogs;

    /// <inheritdoc/>
    public void Show()
    {
        // Hidden, it keeps its state: only one that was minimised has to be told to come back.
        int asOpened = _maximized ? ShowMaximized : ShowNormal;
        int asItWas = Win32.IsIconic(_hwnd) != 0 ? ShowRestore : ShowNormal;
        Win32.ShowWindow(_hwnd, _wasShown ? asItWas : asOpened);
        (IsShown, _wasShown) = (true, true);
    }

    private bool _wasShown;

    /// <inheritdoc/>
    public void Hide()
    {
        Win32.ShowWindow(_hwnd, HideWindow);
        IsShown = false;
    }

    /// <inheritdoc/>
    public void Raise()
    {
        if (Win32.IsIconic(_hwnd) != 0)
        {
            Win32.ShowWindow(_hwnd, ShowRestore);
        }

        Win32.BringWindowToTop(_hwnd);
        Win32.SetForegroundWindow(_hwnd);
    }

    /// <inheritdoc/>
    public void SetParent(IPlatformWindow? parent, bool modal)
    {
        nint owner = parent?.NativeHandle ?? 0;
        Win32.SetWindowLongPtrW(_hwnd, OwnerIndex, owner);
        if (parent is Win32Window { TopMost: true })
        {
            // Windows keeps an owned window above its owner, but not above one kept on top when it's given to it.
            SetTopMost(true);
        }

        if (modal && parent is Win32Window parentWindow)
        {
            _modalParent = parentWindow;
            Win32.EnableWindow(parentWindow._hwnd, 0);
        }
    }

    /// <inheritdoc/>
    public void SetMinimumSize(int width, int height) => (_minWidth, _minHeight) = (width, height);

    /// <inheritdoc/>
    public void SetMaximumSize(int width, int height) => (_maxWidth, _maxHeight) = (width, height);

    /// <inheritdoc/>
    public void SetTitle(string title)
    {
        fixed (char* text = title)
        {
            Win32.SetWindowTextW(_hwnd, text);
        }
    }

    /// <inheritdoc/>
    public void Minimize() => Win32.ShowWindow(_hwnd, ShowMinimize);

    /// <inheritdoc/>
    public void ToggleMaximize() => Win32.ShowWindow(_hwnd, IsMaximized ? ShowRestore : ShowMaximized);

    /// <inheritdoc/>
    public bool BeginMove() => WindowsFrame.BeginMove(_hwnd);

    /// <inheritdoc/>
    public bool ShowWindowMenu(float x, float y)
    {
        const uint PopupSystemMenu = 0x0313; // WM_POPUPSYSTEMMENU: what a right click on a caption sends
        float scale = Scale;
        var at = new NativePoint { X = (int)(x * scale), Y = (int)(y * scale) };
        Win32.ClientToScreen(_hwnd, &at);
        Win32.SendMessageW(_hwnd, PopupSystemMenu, 0, (at.Y << 16) | (at.X & 0xFFFF));
        return true;
    }

    /// <inheritdoc/>
    public void SetMaximizeButton(RectF rect)
    {
        if (Frame != WindowFrame.Custom)
        {
            return;
        }

        float scale = Scale;
        WindowsFrame.SetMaximizeButton(_hwnd, (int)MathF.Floor(rect.X * scale), (int)MathF.Floor(rect.Y * scale),
            (int)MathF.Ceiling(rect.Width * scale), (int)MathF.Ceiling(rect.Height * scale));
    }

    /// <summary>
    /// Windows, from inside <see cref="WindowHooks.ModalSizing"/>: moves the window to the size it was called with now,
    /// as its frame of that size is about to be presented.
    /// </summary>
    public static void MoveToSizing(uint id)
    {
        foreach (Win32Window window in OpenWindows.Values)
        {
            if (window.Id == id)
            {
                WindowsFrame.MoveToSizing(window._hwnd);
                return;
            }
        }
    }

    void IWindowsFrameOwner.PumpModal() => WindowHooks.ModalPump?.Invoke(Id);

    void IWindowsFrameOwner.PumpSizing(int width, int height) => WindowHooks.ModalSizing?.Invoke(Id, width, height);

    void IWindowsFrameOwner.PointerMove(int x, int y)
    {
        float scale = Scale;
        Enqueue(new PlatformEvent
        {
            Kind = PlatformEventKind.PointerMove,
            WindowId = Id,
            X = x / scale,
            Y = y / scale,
            Modifiers = Win32Keys.Modifiers(),
            Timestamp = Stopwatch.GetTimestamp(),
        });
    }

    void IWindowsFrameOwner.PointerButton(int x, int y, bool down)
    {
        float scale = Scale;
        Enqueue(new PlatformEvent
        {
            Kind = down ? PlatformEventKind.PointerDown : PlatformEventKind.PointerUp,
            WindowId = Id,
            Button = PointerButton.Left,
            Clicks = 1,
            X = x / scale,
            Y = y / scale,
            Modifiers = Win32Keys.Modifiers(),
            Timestamp = Stopwatch.GetTimestamp(),
        });
    }

    void IWindowsFrameOwner.PointerLeft() => Enqueue(new PlatformEvent
    {
        Kind = PlatformEventKind.PointerLeave,
        WindowId = Id,
        Timestamp = Stopwatch.GetTimestamp(),
    });

    /// <inheritdoc/>
    public uint DisplayId => (uint)Win32.MonitorFromWindow(_hwnd, MonitorNearest);

    /// <inheritdoc/>
    public string DisplayName
    {
        get
        {
            var info = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
            if (Win32.GetMonitorInfoW(Win32.MonitorFromWindow(_hwnd, MonitorNearest), &info) == 0)
            {
                return "?";
            }

            char* name = (char*)&info.Device;
            if (Win32DisplayNames.Friendly(new ReadOnlySpan<char>(name, 32)) is { } friendly)
            {
                return friendly;
            }

            var device = new DisplayDevice { Size = (uint)sizeof(DisplayDevice) };
            if (Win32.EnumDisplayDevicesW(name, 0, &device, 0) != 0)
            {
                string monitor = new((char*)&device.Description);
                if (monitor.Length > 0)
                {
                    return monitor;
                }
            }

            return new string(name);
        }
    }

    /// <inheritdoc/>
    public float RefreshRate
    {
        get
        {
            const int CurrentSettings = -1; // ENUM_CURRENT_SETTINGS
            var info = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
            if (Win32.GetMonitorInfoW(Win32.MonitorFromWindow(_hwnd, MonitorNearest), &info) == 0)
            {
                return 0;
            }

            var mode = new DisplayMode { Size = (ushort)sizeof(DisplayMode) };
            return Win32.EnumDisplaySettingsW((char*)&info.Device, CurrentSettings, &mode) != 0 ? mode.Frequency : 0;
        }
    }

    /// <summary>The OS's light or dark preference (Unknown where it reports none).</summary>
    public static SystemTheme SystemTheme => s_theme;

    /// <summary>The accent colour the user picked (Settings, Personalisation, Colours); null where it says none.
    /// </summary>
    public static ColorF? SystemAccent => s_accent;

    // DWM keeps it as a DWORD, red in the low byte (0xAABBGGRR), as Settings' accent and the system's own controls use.
    private static ColorF? ReadAccent()
    {
        const int CurrentUser = unchecked((int)0x80000001); // HKEY_CURRENT_USER, sign-extended as a handle
        const uint DwordOnly = 0x10; // RRF_RT_REG_DWORD
        uint accent = 0;
        uint size = sizeof(uint);
        int status;
        fixed (char* key = "Software\\Microsoft\\Windows\\DWM")
        fixed (char* value = "AccentColor")
        {
            status = Win32.RegGetValueW(CurrentUser, key, value, DwordOnly, null, &accent, &size);
        }

        if (status != 0)
        {
            return null;
        }

        return new ColorF((accent & 0xFF) / 255f, ((accent >> 8) & 0xFF) / 255f, ((accent >> 16) & 0xFF) / 255f);
    }

    private static SystemTheme ReadSystemTheme() => ReadPersonalization("AppsUseLightTheme") switch
    {
        null => SystemTheme.Unknown,
        0 => SystemTheme.Dark,
        _ => SystemTheme.Light,
    };

    // The system's "Transparency effects" switch, which is on unless it says otherwise.
    private static bool ReadTransparency() => ReadPersonalization("EnableTransparency") != 0;

    internal static uint? ReadPersonalization(string name)
    {
        const int CurrentUser = unchecked((int)0x80000001); // HKEY_CURRENT_USER, sign-extended as a handle
        const uint DwordOnly = 0x10; // RRF_RT_REG_DWORD
        uint read = 0;
        uint size = sizeof(uint);
        int status;
        fixed (char* key = "Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize")
        fixed (char* value = name)
        {
            status = Win32.RegGetValueW(CurrentUser, key, value, DwordOnly, null, &read, &size);
        }

        return status == 0 ? read : null;
    }

    // A system frame's title bar dark while the system is, and the menus Windows draws for the window (its system
    // menu): DWM and uxtheme draw them light otherwise.
    private void UseDarkTitleBar()
    {
        int dark = s_theme == SystemTheme.Dark ? 1 : 0;
        Win32.DwmSetWindowAttribute(_hwnd, ImmersiveDarkMode, &dark, sizeof(int));
        Win32DarkMenus.UseColours(_hwnd, dark == 1);
    }

    /// <inheritdoc/>
    public bool SetIcon(int width, int height, ReadOnlySpan<byte> rgba)
    {
        const uint IconMessage = 0x0080; // WM_SETICON
        if (width <= 0 || height <= 0 || rgba.Length < width * height * 4)
        {
            return false;
        }

        nint icon = Win32Icon.Create(width, height, rgba);
        if (icon == 0)
        {
            return false;
        }

        Win32.SendMessageW(_hwnd, IconMessage, 0, icon); // small
        Win32.SendMessageW(_hwnd, IconMessage, 1, icon); // big
        if (_icon != 0)
        {
            Win32.DestroyIcon(_icon);
        }

        _icon = icon;
        return true;
    }

    /// <inheritdoc/>
    public NativeSurface GetNativeSurface() =>
        new(NativeSurfaceKind.Win32, Instance, _hwnd) { SeeThrough = _seeThrough };

    /// <inheritdoc/>
    public void Wake() => Win32.PostMessageW(_hwnd, MessagePresentationChanged, 0, 0);

    /// <inheritdoc/>
    public void WakePlain() => Win32.PostMessageW(_hwnd, MessageWake, 0, 0);

    /// <inheritdoc/>
    public void BeforePresent(int pixelWidth, int pixelHeight)
    {
    }

    /// <inheritdoc/>
    public void AfterPresent()
    {
    }

    /// <summary>
    /// Blocks until at least one event (of any window) arrives, or the timeout elapses. Returns false on timeout. A
    /// negative timeout waits for as long as it takes: no CPU while idle.
    /// </summary>
    public static bool WaitAny(out PlatformEvent platformEvent, int timeoutMs = -1)
    {
        const uint Infinite = 0xFFFFFFFF;
        const uint AllInput = 0x04FF; // QS_ALLINPUT
        const uint InputAvailable = 4; // MWMO_INPUTAVAILABLE: input already seen but not taken wakes it too
        long deadline = timeoutMs < 0
            ? long.MaxValue
            : Stopwatch.GetTimestamp() + (long)(timeoutMs * TicksPerMillisecond);
        while (true)
        {
            if (PollAny(out platformEvent))
            {
                return true;
            }

            if (timeoutMs < 0)
            {
                Win32.MsgWaitForMultipleObjectsEx(0, null, Infinite, AllInput, InputAvailable);
                continue;
            }

            double left = (deadline - Stopwatch.GetTimestamp()) / TicksPerMillisecond;
            if (left <= 0)
            {
                return false;
            }

            // A wait's own timeout is the system's tick, 15.6 ms unless some process asked for finer: a timer of high
            // resolution wakes it on time, a timer or an animation's frame not a tick late.
            nint timer = WaitTimer;
            if (timer == 0)
            {
                Win32.MsgWaitForMultipleObjectsEx(0, null, (uint)Math.Ceiling(left), AllInput, InputAvailable);
                continue;
            }

            long due = -(long)(left * 10_000); // relative, in 100 ns
            Win32.SetWaitableTimer(timer, &due, 0, 0, 0, 0);
            Win32.MsgWaitForMultipleObjectsEx(1, &timer, Infinite, AllInput, InputAvailable);
        }
    }

    // The main thread's timer for waits with a timeout, made on first use; 0 where Windows has none of high
    // resolution (before Windows 10 1803).
    private static nint WaitTimer
    {
        get
        {
            const uint HighResolution = 2; // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION
            const uint AllAccess = 0x1F0003; // TIMER_ALL_ACCESS
            if (s_waitTimer == -1)
            {
                s_waitTimer = Win32.CreateWaitableTimerExW(0, null, HighResolution, AllAccess);
            }

            return s_waitTimer;
        }
    }

    private static nint s_waitTimer = -1;

    /// <summary>
    /// A menu that Windows draws is open, or has closed: while it is, only Windows' own loop takes the thread's
    /// messages, and <see cref="PollAny"/> hands over the events they brought.
    /// </summary>
    internal static void HoldForMenu(bool open) => s_dispatching += open ? 1 : -1;

    /// <summary>The next pending event of any window, if there is one.</summary>
    public static bool PollAny(out PlatformEvent platformEvent)
    {
        if (Pending.Count == 0 && s_dispatching == 0)
        {
            Pump();
        }

        return Pending.TryDequeue(out platformEvent);
    }

    // Messages waiting, each through its window's procedure, which queues what it means, until one meant something:
    // the queue stays a few events long however many messages wait. Not from inside a procedure (Windows' size loop
    // runs the app from one): the messages are that loop's to take.
    private static void Pump()
    {
        const uint Remove = 1; // PM_REMOVE
        const uint QuitMessage = 0x0012; // WM_QUIT
        NativeMessage message;
        while (Pending.Count == 0 && Win32.PeekMessageW(&message, 0, 0, 0, Remove) != 0)
        {
            if (message.Message == QuitMessage)
            {
                Pending.Enqueue(new PlatformEvent { Kind = PlatformEventKind.Quit });
                continue;
            }

            Win32.TranslateMessage(&message);
            Win32.DispatchMessageW(&message);
        }
    }

    // An event for the app; text past what one event holds follows in more of them.
    private static void Enqueue(in PlatformEvent platformEvent) => Pending.Enqueue(platformEvent);

    private void EnqueueText(PlatformEventKind kind, ReadOnlySpan<char> text, long timestamp, float x = 0, float y = 0)
    {
        do
        {
            var platformEvent = new PlatformEvent { Kind = kind, WindowId = Id, Timestamp = timestamp, X = x, Y = y };
            int taken = platformEvent.SetText(text);
            if (taken == 0 && text.Length > 0)
            {
                taken = Math.Min(text.Length, 1); // a lone surrogate at the end: kept rather than lost
                platformEvent.SetText(text[..taken]);
            }

            text = text[taken..];
            platformEvent.Continued = text.Length > 0 && kind != PlatformEventKind.TextInput;
            Pending.Enqueue(platformEvent);
        }
        while (text.Length > 0);
    }

    // When the message being handled was made, on the Stopwatch's clock: its own time in milliseconds, aged by the
    // tick count now, as input waits in the queue before it's read.
    private static long MessageTimestamp()
    {
        long now = Stopwatch.GetTimestamp();
        uint age = Win32.GetTickCount() - (uint)Win32.GetMessageTime();
        return age > 10_000 ? now : now - (long)(age * TicksPerMillisecond);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (!OpenWindows.ContainsKey(_hwnd))
        {
            return;
        }

        StopDrops();
        if (_modalParent != null)
        {
            // Before this window goes, so the focus goes back to the parent rather than another app.
            Win32.EnableWindow(_modalParent._hwnd, 1);
            _modalParent = null;
        }

        Win32.WTSUnRegisterSessionNotification(_hwnd);
        Win32.DestroyWindow(_hwnd);
        OpenWindows.Remove(_hwnd);
        if (_icon != 0)
        {
            Win32.DestroyIcon(_icon);
            _icon = 0;
        }

        if (OpenWindows.Count == 0)
        {
            Pending.Clear();
        }
    }
}
