using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Win32;

/// <summary>The window procedure: each message the app hears of, as the event it means.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed unsafe partial class Win32Window
{
    // Messages (winuser.h), named in words.
    private const uint MessageNonClientCreate = 0x0081;
    private const uint MessageMove = 0x0003;
    private const uint MessageSize = 0x0005;
    private const uint MessageSetFocus = 0x0007;
    private const uint MessageKillFocus = 0x0008;
    private const uint MessagePaint = 0x000F;
    private const uint MessageClose = 0x0010;
    private const uint MessageEndSession = 0x0016;
    private const uint MessageQueryEndSession = 0x0011;
    private const uint MessageSizing = 0x0214;
    private const uint MessageEnterSizeMove = 0x0231;
    private const uint MessageExitSizeMove = 0x0232;
    private const uint MessageEraseBackground = 0x0014;
    private const uint MessageShowWindow = 0x0018;
    private const uint MessageSettingChange = 0x001A;
    private const uint MessageDisplayChange = 0x007E;
    private const uint MessageSetCursor = 0x0020;
    private const uint MessageGetMinMaxInfo = 0x0024;
    private const uint MessageWindowPosChanged = 0x0047;
    private const uint MessageNonClientHitTest = 0x0084;
    private const uint MessageKeyDown = 0x0100;
    private const uint MessageKeyUp = 0x0101;
    private const uint MessageChar = 0x0102;
    private const uint MessageSystemKeyDown = 0x0104;
    private const uint MessageSystemKeyUp = 0x0105;
    private const uint MessageSystemCommand = 0x0112;
    private const uint MessageImeStartComposition = 0x010D;
    private const uint MessageImeEndComposition = 0x010E;
    private const uint MessageImeComposition = 0x010F;
    private const uint MessageMouseMove = 0x0200;
    private const uint MessageLeftDown = 0x0201;
    private const uint MessageLeftUp = 0x0202;
    private const uint MessageRightDown = 0x0204;
    private const uint MessageRightUp = 0x0205;
    private const uint MessageMiddleDown = 0x0207;
    private const uint MessageMiddleUp = 0x0208;
    private const uint MessageWheel = 0x020A;
    private const uint MessageExtraDown = 0x020B;
    private const uint MessageExtraUp = 0x020C;
    private const uint MessageHorizontalWheel = 0x020E;
    private const uint MessageTouch = 0x0240;
    private const uint MessageImeSetContext = 0x0281;
    private const uint MessageMouseLeave = 0x02A3;
    private const uint MessageSessionChange = 0x02B1;
    private const uint MessageDpiChanged = 0x02E0;
    private const nint HitClient = 1;
    private const nint HitTop = 12;
    private const nint HitTopLeft = 13;
    private const nint HitTopRight = 14;
    private const int SizeMinimized = 1;
    private const nint SessionLock = 7;
    private const nint SessionUnlock = 8;
    private const uint KeyMenu = 0xF100; // SC_KEYMENU

    /// <summary>How far in from the top of a window without a system frame a press resizes it, logical px.</summary>
    public const float ResizeBorder = 6;

    // A press this far along the top from a corner resizes from the corner.
    private const float ResizeCorner = 16;

    // The lines a wheel notch scrolls down and across, Windows' settings, read again on activation.
    private static uint s_wheelLines = WindowsSettings.WheelLines(), s_wheelChars = WindowsSettings.WheelChars();

    [UnmanagedCallersOnly]
    private static nint WindowProcedure(nint hwnd, uint message, nint wParam, nint lParam)
    {
        if (!OpenWindows.TryGetValue(hwnd, out Win32Window? window))
        {
            if (message == MessageNonClientCreate && s_creating != null)
            {
                OpenWindows[hwnd] = s_creating;
            }

            return Win32.DefWindowProcW(hwnd, message, wParam, lParam);
        }

        s_dispatching++;
        try
        {
            return window.Handle(message, wParam, lParam, out bool handled) is var result && handled
                ? result
                : Win32.DefWindowProcW(hwnd, message, wParam, lParam);
        }
        catch (Exception error)
        {
            // An exception can't cross into user32: it's said, and the message left to Windows.
            Console.Error.WriteLine("[cushtyui] window procedure: " + error);
            return Win32.DefWindowProcW(hwnd, message, wParam, lParam);
        }
        finally
        {
            s_dispatching--;
        }
    }

    // What a message means to the app: true with the procedure's result when it's answered here, false for Windows'.
    private nint Handle(uint message, nint wParam, nint lParam, out bool handled)
    {
        handled = true;
        switch (message)
        {
            case MessageClose:
                Enqueue(new PlatformEvent { Kind = PlatformEventKind.CloseRequested, WindowId = Id });
                return 0;
            case MessageQueryEndSession:
                return AskBeforeSessionEnds(lParam);
            case MessageEnterSizeMove:
                _inSizeMove = true;
                break;
            case MessageSizing when _inSizeMove && !_resizing:
                // The size loop resizes rather than moves.
                _resizing = true;
                Enqueue(new PlatformEvent { Kind = PlatformEventKind.WindowStateChanged, WindowId = Id });
                break;
            case MessageExitSizeMove:
                _inSizeMove = false;
                if (_resizing)
                {
                    _resizing = false;
                    Enqueue(new PlatformEvent { Kind = PlatformEventKind.WindowStateChanged, WindowId = Id });
                }

                break;
            case MessageEndSession when wParam != 0:
                Enqueue(new PlatformEvent { Kind = PlatformEventKind.Quit });
                return 0;
            case MessageEraseBackground:
                return 1; // the renderer covers it all
            case MessagePaint:
                Win32.ValidateRect(_hwnd, null);
                QueueSizeChange(SizeReason.Exposed);
                return 0;
            case MessageShowWindow when wParam != 0:
                IsShown = true;
                QueueSizeChange(SizeReason.Shown);
                break;
            case MessageSize:
                OnSize((int)wParam);
                return 0;
            case MessageMove:
                TrackBounds();
                if (IsShown)
                {
                    Enqueue(new PlatformEvent { Kind = PlatformEventKind.WindowStateChanged, WindowId = Id });
                }

                break;
            case MessageWindowPosChanged:
                NoteMonitor();
                break;
            case MessageDpiChanged:
                {
                    // The size Windows suggests keeps the window's logical size at the new scale.
                    var suggested = (NativeRect*)lParam;
                    Win32.SetWindowPos(_hwnd, 0, suggested->Left, suggested->Top, suggested->Right - suggested->Left,
                        suggested->Bottom - suggested->Top, SwpNoZOrder | SwpNoActivate);
                    QueueSizeChange(SizeReason.Resized);
                    return 0;
                }

            case MessageGetMinMaxInfo:
                TrackSizes((MinMaxInfo*)lParam);
                return 0;
            case MessageNonClientHitTest when Frame == WindowFrame.Custom:
                return HitTest(lParam);
            case MessageSetFocus:
                s_wheelLines = WindowsSettings.WheelLines(); // no message says the setting changed
                s_wheelChars = WindowsSettings.WheelChars();
                Enqueue(new PlatformEvent { Kind = PlatformEventKind.Activated, WindowId = Id });
                break;
            case MessageKillFocus:
                Enqueue(new PlatformEvent { Kind = PlatformEventKind.Deactivated, WindowId = Id });
                break;
            case MessageDisplayChange: // the display's resolution or refresh rate
                Enqueue(new PlatformEvent { Kind = PlatformEventKind.DisplayChanged, WindowId = Id });
                break;
            case MessageSettingChange:
                OnSettingChange(lParam);
                break;
            case MessageSessionChange when wParam == SessionLock:
                Enqueue(new PlatformEvent { Kind = PlatformEventKind.ScreenLocked, WindowId = Id });
                return 0;
            case MessageSessionChange when wParam == SessionUnlock:
                Enqueue(new PlatformEvent { Kind = PlatformEventKind.ScreenUnlocked, WindowId = Id });
                return 0;
            case MessageSetCursor when (lParam & 0xFFFF) == HitClient:
                Win32.SetCursor(CursorHandle(s_cursor));
                return 1;
            // Alt and F10 are the app's keys, not the way into a menu bar there isn't; Alt+Space opens the window's
            // system menu.
            case MessageSystemCommand when ((uint)wParam & 0xFFF0) == KeyMenu && lParam != ' ':
                return 0;
            case MessagePresentationChanged:
                Enqueue(new PlatformEvent { Kind = PlatformEventKind.PresentationChanged, WindowId = Id });
                return 0;
            case MessageWake:
                Enqueue(new PlatformEvent { Kind = PlatformEventKind.Wake, WindowId = Id });
                return 0;
            default:
                return HandleInput(message, wParam, lParam, out handled);
        }

        handled = false;
        return 0;
    }

    private nint HandleInput(uint message, nint wParam, nint lParam, out bool handled)
    {
        handled = true;
        switch (message)
        {
            case MessageMouseMove:
                OnMouseMove(lParam);
                return 0;
            case MessageMouseLeave:
                _tracking = false;
                Enqueue(new PlatformEvent { Kind = PlatformEventKind.PointerLeave, WindowId = Id });
                return 0;
            case MessageLeftDown or MessageRightDown or MessageMiddleDown or MessageExtraDown:
            case MessageLeftUp or MessageRightUp or MessageMiddleUp or MessageExtraUp:
                OnButton(message, wParam, lParam);
                return message is MessageExtraDown or MessageExtraUp ? 1 : 0;
            case MessageWheel:
                OnWheel(0, (short)((wParam >> 16) & 0xFFFF) / 120f, lParam);
                return 0;
            case MessageHorizontalWheel:
                OnWheel((short)((wParam >> 16) & 0xFFFF) / 120f, 0, lParam);
                return 0;
            case MessageTouch:
                OnTouch(wParam, lParam);
                break;
            case MessageKeyDown or MessageSystemKeyDown or MessageKeyUp or MessageSystemKeyUp:
                OnKey(message, wParam, lParam);
                // Alt+F4 closes, as on any window; Windows makes the rest of Alt's keys a menu's.
                bool altF4 = message == MessageSystemKeyDown && (int)wParam == 0x73;
                handled = !altF4 && message is not (MessageSystemKeyDown or MessageSystemKeyUp);
                return 0;
            case MessageChar:
                OnChar((char)wParam);
                return 0;
            case MessageImeSetContext:
                {
                    // The composition is the app's to draw, at its caret; the IME draws only its candidate list.
                    const long ShowComposition = 0x80000000; // ISC_SHOWUICOMPOSITIONWINDOW
                    return Win32.DefWindowProcW(_hwnd, message, wParam, (nint)(lParam & ~ShowComposition));
                }

            case MessageImeStartComposition:
                return 0;
            case MessageImeComposition:
                OnComposition(lParam);
                return 0;
            case MessageImeEndComposition:
                EnqueueText(PlatformEventKind.TextEditing, [], Stopwatch.GetTimestamp());
                return 0;
        }

        handled = false;
        return 0;
    }

    private void OnSize(int kind)
    {
        if (kind == SizeMinimized)
        {
            _minimized = true;
            Enqueue(new PlatformEvent { Kind = PlatformEventKind.Hidden, WindowId = Id });
            return;
        }

        // Back from the task bar: Shown when the size is as it was.
        SizeReason reason = _minimized ? SizeReason.Restored : SizeReason.Resized;
        _minimized = false;
        TrackBounds();
        QueueSizeChange(reason);
    }

    private enum SizeReason : byte
    {
        Resized,
        Shown,
        Restored,
        Exposed,
    }

    // The window was resized, shown, restored or exposed, or its scale changed: Resized when its size or scale differ
    // from the last told (or it was just shown), else Exposed, Shown or nothing, as the SDL window tells it.
    private void QueueSizeChange(SizeReason reason)
    {
        (int width, int height) = PixelSize;
        float scale = Scale;
        var platformEvent = new PlatformEvent
        {
            WindowId = Id,
            Width = width,
            Height = height,
            Scale = scale,
            Timestamp = Stopwatch.GetTimestamp(),
        };
        bool unchanged = width == _lastWidth && height == _lastHeight && scale == _lastScale;
        if (unchanged && reason != SizeReason.Shown)
        {
            platformEvent.Kind = reason switch
            {
                SizeReason.Exposed => PlatformEventKind.Exposed,
                SizeReason.Restored => PlatformEventKind.Shown,
                _ => PlatformEventKind.None,
            };
            if (platformEvent.Kind != PlatformEventKind.None)
            {
                Enqueue(platformEvent);
            }

            return;
        }

        (_lastWidth, _lastHeight, _lastScale) = (width, height, scale);
        platformEvent.Kind = PlatformEventKind.Resized;
        if (!ResizeWaiting(Pending, in platformEvent))
        {
            Enqueue(platformEvent);
        }
    }

    // A drag of the window's edge runs in Windows' own loop, where the app takes each size as it's told of it and
    // leaves the queue alone: one event a size waited there, and the app went through them all once the button was up,
    // laid out again at each size the window had had. So events still waiting take the new size: true if one of them
    // is a resize, which says it for this one.
    internal static bool ResizeWaiting(Queue<PlatformEvent> pending, in PlatformEvent resized)
    {
        bool waiting = false;
        for (int left = pending.Count; left > 0; left--)
        {
            PlatformEvent queued = pending.Dequeue();
            bool resize = queued.Kind == PlatformEventKind.Resized;
            if (queued.WindowId == resized.WindowId && (resize || queued.Kind == PlatformEventKind.Exposed))
            {
                (queued.Width, queued.Height, queued.Scale) = (resized.Width, resized.Height, resized.Scale);
                waiting |= resize;
            }

            pending.Enqueue(queued);
        }

        return waiting;
    }

    // The bounds the window restores to, kept from its moves and resizes while it is neither maximized nor minimized.
    private void TrackBounds()
    {
        if (IsRestored && IsShown)
        {
            _restored = CurrentBounds();
        }
    }

    private void NoteMonitor()
    {
        nint monitor = Win32.MonitorFromWindow(_hwnd, MonitorNearest);
        if (monitor != _monitor)
        {
            _monitor = monitor;
            Enqueue(new PlatformEvent { Kind = PlatformEventKind.DisplayChanged, WindowId = Id });
        }
    }

    private void OnSettingChange(nint lParam)
    {
        if (lParam == 0 || !new ReadOnlySpan<char>((char*)lParam, 17).SequenceEqual("ImmersiveColorSet"))
        {
            return;
        }

        // A change of accent, or of the transparency switch, comes as one of the colour set too.
        bool transparency = ReadTransparency();
        if (transparency != s_transparency)
        {
            s_transparency = transparency;
            foreach (Win32Window open in OpenWindows.Values)
            {
                if (open._seeThrough)
                {
                    Enqueue(new PlatformEvent { Kind = PlatformEventKind.WindowStateChanged, WindowId = open.Id });
                }
            }
        }

        SystemTheme theme = ReadSystemTheme();
        ColorF? accent = ReadAccent();
        if (theme == s_theme && accent == s_accent)
        {
            return; // every window hears it; the app once
        }

        s_accent = accent;
        s_theme = theme;
        Win32DarkMenus.ThemeChanged();
        foreach (Win32Window open in OpenWindows.Values)
        {
            open.UseDarkTitleBar();
        }

        Enqueue(new PlatformEvent { Kind = PlatformEventKind.SystemThemeChanged, SystemTheme = theme });
    }

    // The smallest and largest the window's edge may be dragged to: the app's, with the system's frame round them.
    // A bare window maximises to the work area, as one with a frame does, not over the task bar.
    private void TrackSizes(MinMaxInfo* info)
    {
        if (_minWidth > 0 || _minHeight > 0)
        {
            (int width, int height) = WindowSize(_minWidth, _minHeight);
            info->MinTrackSize.X = Math.Max(info->MinTrackSize.X, width);
            info->MinTrackSize.Y = Math.Max(info->MinTrackSize.Y, height);
        }

        if (_maxWidth > 0 || _maxHeight > 0)
        {
            (int width, int height) = WindowSize(_maxWidth, _maxHeight);
            info->MaxTrackSize.X = _maxWidth > 0 ? width : info->MaxTrackSize.X;
            info->MaxTrackSize.Y = _maxHeight > 0 ? height : info->MaxTrackSize.Y;
        }

        if (Frame == WindowFrame.None && !_fullScreen)
        {
            var monitor = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
            Win32.GetMonitorInfoW(Win32.MonitorFromWindow(_hwnd, MonitorNearest), &monitor);
            info->MaxPosition.X = monitor.Work.Left - monitor.Monitor.Left;
            info->MaxPosition.Y = monitor.Work.Top - monitor.Monitor.Top;
            info->MaxSize.X = monitor.Work.Right - monitor.Work.Left;
            info->MaxSize.Y = monitor.Work.Bottom - monitor.Work.Top;
        }
    }

    // A client area of logical px as the window's size, with the system's frame round it where it draws one.
    private (int Width, int Height) WindowSize(int logicalWidth, int logicalHeight)
    {
        float scale = Scale;
        var rect = new NativeRect
        {
            Right = (int)MathF.Ceiling(logicalWidth * scale),
            Bottom = (int)MathF.Ceiling(logicalHeight * scale),
        };
        if (Frame == WindowFrame.System)
        {
            uint style = (uint)Win32.GetWindowLongPtrW(_hwnd, StyleIndex);
            Win32.AdjustWindowRectExForDpi(&rect, style, 0, ExtendedAppWindow, Win32.GetDpiForWindow(_hwnd));
        }

        return (rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    // A frame of the app's own: the top edge resizes from inside, a few px deep, the corners from further along it.
    // The other edges are the system's sizing border, outside the window (WindowsFrame answers for those).
    private nint HitTest(nint lParam)
    {
        if (!_resizable || IsMaximized)
        {
            return HitClient;
        }

        var at = new NativePoint { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
        Win32.ScreenToClient(_hwnd, &at);
        float scale = Scale;
        (int width, _) = PixelSize;
        if (at.Y >= ResizeBorder * scale)
        {
            return HitClient;
        }

        if (at.X < ResizeCorner * scale)
        {
            return HitTopLeft;
        }

        return at.X >= width - (ResizeCorner * scale) ? HitTopRight : HitTop;
    }
}
