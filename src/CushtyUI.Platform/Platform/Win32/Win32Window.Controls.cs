namespace CushtyUI.Platform.Win32;

// What the app asks of its window: its state (full screen too), its bounds, kept on top, a resize from an edge it
// draws, and the screen it is on.
internal sealed unsafe partial class Win32Window
{
    private const int ExtendedStyleIndex = -20; // GWL_EXSTYLE
    private const uint ExtendedTopMost = 0x00000008; // WS_EX_TOPMOST
    private const uint SwpFrameChanged = 0x20;
    private const uint SwpNoOwnerZOrder = 0x200;
    private const nint TopMostWindow = -1, NotTopMostWindow = -2; // HWND_TOPMOST, HWND_NOTOPMOST

    private bool _fullScreen, _inSizeMove, _resizing, _closeRefused;
    private nint _windowedStyle;
    private WindowPlacement _windowedPlacement;

    /// <inheritdoc/>
    public WindowState State
    {
        get
        {
            if (_fullScreen)
            {
                return WindowState.FullScreen;
            }

            if (Win32.IsIconic(_hwnd) != 0)
            {
                return WindowState.Minimized;
            }

            return Win32.IsZoomed(_hwnd) != 0 ? WindowState.Maximized : WindowState.Normal;
        }
    }

    /// <inheritdoc/>
    public void SetState(WindowState state)
    {
        if (state != WindowState.FullScreen && _fullScreen)
        {
            LeaveFullScreen();
        }

        switch (state)
        {
            case WindowState.Normal:
                ShowRestoredSize();
                break;
            case WindowState.Minimized:
                Win32.ShowWindow(_hwnd, ShowMinimize);
                break;
            case WindowState.Maximized:
                Win32.ShowWindow(_hwnd, ShowMaximized);
                break;
            case WindowState.FullScreen when !_fullScreen:
                EnterFullScreen();
                break;
        }
    }

    // Normal is the window at its own size, even from minimised when it was maximised before, where a restore would
    // maximise it again.
    private void ShowRestoredSize()
    {
        const uint ShowAtOwnSize = 1; // SW_SHOWNORMAL
        const uint RestoresToMaximized = 2; // the placement flag a restore from minimised follows
        var placement = new WindowPlacement { Length = (uint)sizeof(WindowPlacement) };
        Win32.GetWindowPlacement(_hwnd, &placement);
        placement.ShowCommand = ShowAtOwnSize;
        placement.Flags &= ~RestoresToMaximized;
        Win32.SetWindowPlacement(_hwnd, &placement);
    }

    // A borderless window over the whole monitor, not the display's exclusive mode: the style and placement it had
    // are kept to go back to.
    private void EnterFullScreen()
    {
        var placement = new WindowPlacement { Length = (uint)sizeof(WindowPlacement) };
        Win32.GetWindowPlacement(_hwnd, &placement);
        _windowedPlacement = placement;
        _windowedStyle = Win32.GetWindowLongPtrW(_hwnd, StyleIndex);
        _restored = RestoredBounds;
        _fullScreen = true;
        var monitor = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
        Win32.GetMonitorInfoW(Win32.MonitorFromWindow(_hwnd, MonitorNearest), &monitor);
        nint style = unchecked((nint)(StylePopup | StyleVisible | StyleClipChildren | StyleClipSiblings));
        Win32.SetWindowLongPtrW(_hwnd, StyleIndex, style);
        NativeRect area = monitor.Monitor;
        Win32.SetWindowPos(
            _hwnd, 0, area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top,
            SwpNoZOrder | SwpNoOwnerZOrder | SwpFrameChanged);
        Enqueue(new PlatformEvent { Kind = PlatformEventKind.WindowStateChanged, WindowId = Id });
    }

    private void LeaveFullScreen()
    {
        _fullScreen = false;
        Win32.SetWindowLongPtrW(_hwnd, StyleIndex, _windowedStyle);
        WindowPlacement placement = _windowedPlacement;
        Win32.SetWindowPlacement(_hwnd, &placement);
        Win32.SetWindowPos(
            _hwnd, 0, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoOwnerZOrder | SwpFrameChanged);
        Enqueue(new PlatformEvent { Kind = PlatformEventKind.WindowStateChanged, WindowId = Id });
    }

    /// <inheritdoc/>
    public WindowBounds Bounds => CurrentBounds();

    /// <inheritdoc/>
    public void SetBounds(WindowBounds bounds)
    {
        WindowBounds now = RestoredBounds;
        var wanted = new WindowBounds(bounds.X ?? now.X, bounds.Y ?? now.Y, bounds.Width, bounds.Height);
        if (IsRestored)
        {
            Place(wanted, (uint)Win32.GetWindowLongPtrW(_hwnd, StyleIndex));
            return;
        }

        // Maximised, minimised or full screen: the bounds it goes back to.
        _restored = wanted;
        float scale = Scale;
        // The client area's top-left given; the frame round it starts further out.
        uint style = (uint)(_fullScreen ? _windowedStyle : Win32.GetWindowLongPtrW(_hwnd, StyleIndex));
        int clientWidth = (int)MathF.Round(wanted.Width * scale);
        int clientHeight = (int)MathF.Round(wanted.Height * scale);
        NativeRect frame = FrameAround(clientWidth, clientHeight, style);
        int width = frame.Right - frame.Left, height = frame.Bottom - frame.Top;
        int left = (wanted.X ?? 0) + frame.Left, top = (wanted.Y ?? 0) + frame.Top;

        ref WindowPlacement placement = ref _windowedPlacement;
        if (!_fullScreen)
        {
            placement = new WindowPlacement { Length = (uint)sizeof(WindowPlacement) };
            fixed (WindowPlacement* read = &placement)
            {
                Win32.GetWindowPlacement(_hwnd, read);
            }
        }

        // The normal position is in the work area's coordinates, which differ from the screen's by the task bar.
        var monitor = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
        Win32.GetMonitorInfoW(Win32.MonitorFromWindow(_hwnd, MonitorNearest), &monitor);
        int workX = monitor.Work.Left - monitor.Monitor.Left, workY = monitor.Work.Top - monitor.Monitor.Top;
        placement.NormalPosition = new NativeRect
        {
            Left = left - workX,
            Top = top - workY,
            Right = left - workX + width,
            Bottom = top - workY + height,
        };
        if (!_fullScreen)
        {
            fixed (WindowPlacement* write = &placement)
            {
                Win32.SetWindowPlacement(_hwnd, write);
            }
        }
    }

    /// <inheritdoc/>
    public bool TopMost => ((uint)Win32.GetWindowLongPtrW(_hwnd, ExtendedStyleIndex) & ExtendedTopMost) != 0;

    /// <inheritdoc/>
    public void SetTopMost(bool topMost)
    {
        Win32.SetWindowPos(
            _hwnd, topMost ? TopMostWindow : NotTopMostWindow, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        Enqueue(new PlatformEvent { Kind = PlatformEventKind.WindowStateChanged, WindowId = Id });
    }

    // Windows 11 22H2, the first with a backdrop an app can ask for by name.
    private static bool BlursDesktop => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    private readonly bool _seeThrough; // made to have the desktop show through it

    /// <inheritdoc/>
    public bool CanBlurDesktop => _seeThrough && s_transparency;

    /// <inheritdoc/>
    public void SetDesktopBlur(bool blurred)
    {
        if (!_seeThrough)
        {
            return;
        }

        const uint SystemBackdropType = 38; // DWMWA_SYSTEMBACKDROP_TYPE
        const int UsualBackdrop = 0, BlurredBackdrop = 3; // DWMSBT_AUTO, DWMSBT_TRANSIENTWINDOW (acrylic)
        int backdrop = blurred ? BlurredBackdrop : UsualBackdrop;
        Win32.DwmSetWindowAttribute(_hwnd, SystemBackdropType, &backdrop, sizeof(int));
    }

    /// <inheritdoc/>
    public bool BeginResize(FrameEdge edge)
    {
        // WM_NCHITTEST's answers for each edge, which a press there hands to the system's size loop.
        const nint HitLeft = 10, HitRight = 11, HitTopEdge = 12, HitTopLeftCorner = 13, HitTopRightCorner = 14;
        const nint HitBottom = 15, HitBottomLeft = 16, HitBottomRight = 17;
        const uint NonClientLeftDown = 0x00A1; // WM_NCLBUTTONDOWN
        nint hit = edge switch
        {
            FrameEdge.Left => HitLeft,
            FrameEdge.Right => HitRight,
            FrameEdge.Top => HitTopEdge,
            FrameEdge.TopLeft => HitTopLeftCorner,
            FrameEdge.TopRight => HitTopRightCorner,
            FrameEdge.Bottom => HitBottom,
            FrameEdge.BottomLeft => HitBottomLeft,
            FrameEdge.BottomRight => HitBottomRight,
            _ => 0,
        };
        NativePoint at;
        if (hit == 0 || !_resizable || IsMaximized || _fullScreen || Win32.GetCursorPos(&at) == 0)
        {
            return false;
        }

        // The app holds the mouse for the press; let go so the system can take it.
        Win32.ReleaseCapture();
        Win32.PostMessageW(_hwnd, NonClientLeftDown, hit, (at.Y << 16) | (at.X & 0xFFFF));
        return true;
    }

    /// <inheritdoc/>
    public bool IsResizing => _resizing;

    /// <inheritdoc/>
    public void RequestAttention()
    {
        const uint FlashAll = 0x3, FlashUntilForeground = 0xC; // FLASHW_ALL | FLASHW_TIMERNOFG
        var flash = new FlashInfo
        {
            Size = (uint)sizeof(FlashInfo),
            Window = _hwnd,
            Flags = FlashAll | FlashUntilForeground,
        };
        Win32.FlashWindowEx(&flash);
    }

    /// <inheritdoc/>
    public void AnswerClose(bool closing) => _closeRefused = !closing;

    /// <inheritdoc/>
    public void SetButtons(bool minimize, bool maximize)
    {
        uint style = (uint)Win32.GetWindowLongPtrW(_hwnd, StyleIndex);
        style = minimize ? style | StyleMinimizeBox : style & ~StyleMinimizeBox;
        style = maximize && _resizable ? style | StyleMaximizeBox : style & ~StyleMaximizeBox;
        Win32.SetWindowLongPtrW(_hwnd, StyleIndex, unchecked((nint)style));
        Win32.SetWindowPos(_hwnd, 0, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    // WM_QUERYENDSESSION: the session is ending (shutting down, or signing out). The app is asked now, on this
    // thread, as Windows waits on the answer: it can save, and keep the window open to say why the session should
    // wait, which Windows then shows the user.
    private nint AskBeforeSessionEnds(nint lParam)
    {
        const long LogOffFlag = 0x80000000; // ENDSESSION_LOGOFF
        CloseReason reason = (lParam & LogOffFlag) != 0 ? CloseReason.LogOff : CloseReason.Shutdown;
        _closeRefused = false;
        Enqueue(new PlatformEvent { Kind = PlatformEventKind.CloseRequested, WindowId = Id, CloseReason = reason });
        ((IWindowsFrameOwner)this).PumpModal();
        return _closeRefused ? 0 : 1;
    }

    /// <inheritdoc/>
    public ScreenInfo Screen
    {
        get
        {
            var monitor = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
            Win32.GetMonitorInfoW(Win32.MonitorFromWindow(_hwnd, MonitorNearest), &monitor);
            float scale = Scale;
            return new ScreenInfo(
                DisplayName, scale, RefreshRate, Logical(monitor.Monitor, scale), Logical(monitor.Work, scale));
        }
    }

    // A rectangle on the screen as bounds: its top-left in screen coordinates, its size in logical px.
    private static WindowBounds Logical(NativeRect rect, float scale) => new(
        rect.Left,
        rect.Top,
        (int)MathF.Round((rect.Right - rect.Left) / scale),
        (int)MathF.Round((rect.Bottom - rect.Top) / scale));
}
