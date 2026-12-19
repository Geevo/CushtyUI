using System.Diagnostics;

namespace GpuCs.Platform.Win32;

/// <summary>The pointer, the wheel, touch, keys, typed text and the IME's composition.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed unsafe partial class Win32Window
{
    private const uint TouchSignatureMask = 0xFFFFFF00;
    private const uint TouchSignature = 0xFF515700; // MI_WP_SIGNATURE: a mouse message Windows made from a pen or touch
    private const uint FromTouch = 0x80; // of those, a touch's (a pen's is the mouse's)
    private const int MetricDoubleClickWidth = 36; // SM_CXDOUBLECLK
    private const int MetricDoubleClickHeight = 37;

    private bool _tracking; // TrackMouseEvent asked for the pointer's leaving
    private int _buttonsDown; // a bit for each button held, while the window holds the mouse
    // The last press, for counting clicks: its button, where and when.
    private PointerButton _lastButton;
    private int _lastX, _lastY;
    private long _lastPressAt;
    private byte _clicks;
    // The first finger down while none is, until it lifts; others are left out.
    private bool _touching;
    private uint _touchFinger;
    private readonly TouchInput[] _touches = new TouchInput[16];
    // Text input: on or off, and the half of a pair of UTF-16 surrogates that came first.
    private bool _textInput;
    private char _highSurrogate;
    private char[] _composition = new char[64];

    private static bool IsFromTouch()
    {
        uint extra = (uint)Win32.GetMessageExtraInfo();
        return (extra & TouchSignatureMask) == TouchSignature && (extra & FromTouch) != 0;
    }

    private void OnMouseMove(nint lParam)
    {
        if (IsFromTouch())
        {
            return; // the touch comes as touch events
        }

        if (!_tracking)
        {
            const uint Leave = 2; // TME_LEAVE
            var track = new TrackMouse { Size = (uint)sizeof(TrackMouse), Flags = Leave, Window = _hwnd };
            _tracking = Win32.TrackMouseEvent(&track) != 0;
        }

        float scale = Scale;
        Enqueue(new PlatformEvent
        {
            Kind = PlatformEventKind.PointerMove,
            WindowId = Id,
            X = (short)(lParam & 0xFFFF) / scale,
            Y = (short)((lParam >> 16) & 0xFFFF) / scale,
            Modifiers = Win32Keys.Modifiers(),
            Timestamp = MessageTimestamp(),
        });
    }

    private void OnButton(uint message, nint wParam, nint lParam)
    {
        if (IsFromTouch())
        {
            return;
        }

        bool down = message is MessageLeftDown or MessageRightDown or MessageMiddleDown or MessageExtraDown;
        PointerButton button = message switch
        {
            MessageLeftDown or MessageLeftUp => PointerButton.Left,
            MessageRightDown or MessageRightUp => PointerButton.Right,
            MessageMiddleDown or MessageMiddleUp => PointerButton.Middle,
            _ => ((wParam >> 16) & 0xFFFF) == 1 ? PointerButton.Back : PointerButton.Forward,
        };
        int x = (short)(lParam & 0xFFFF);
        int y = (short)((lParam >> 16) & 0xFFFF);
        long timestamp = MessageTimestamp();
        int bit = 1 << (int)button;
        if (down)
        {
            // The window holds the mouse while a button is down, so a drag past its edge goes on.
            if (_buttonsDown == 0)
            {
                Win32.SetCapture(_hwnd);
            }

            // A press outside a window of the system's in this one (a web page) takes the keyboard back from it.
            if (_focusedChild != 0 && Win32.GetFocus() != _hwnd)
            {
                Win32.SetFocus(_hwnd);
            }

            _buttonsDown |= bit;
            CountClick(button, x, y, timestamp);
        }
        else
        {
            _buttonsDown &= ~bit;
            if (_buttonsDown == 0)
            {
                Win32.ReleaseCapture();
            }
        }

        float scale = Scale;
        Enqueue(new PlatformEvent
        {
            Kind = down ? PlatformEventKind.PointerDown : PlatformEventKind.PointerUp,
            WindowId = Id,
            Button = button,
            X = x / scale,
            Y = y / scale,
            Clicks = _clicks,
            Modifiers = Win32Keys.Modifiers(),
            Timestamp = timestamp,
        });
    }

    // A press of the same button soon enough after the last, near enough to it, is one more click of a run.
    private void CountClick(PointerButton button, int x, int y, long timestamp)
    {
        long within = (long)(Win32.GetDoubleClickTime() * TicksPerMillisecond);
        int nearX = Win32.GetSystemMetrics(MetricDoubleClickWidth) / 2;
        int nearY = Win32.GetSystemMetrics(MetricDoubleClickHeight) / 2;
        bool again = button == _lastButton && timestamp - _lastPressAt <= within
            && Math.Abs(x - _lastX) <= nearX && Math.Abs(y - _lastY) <= nearY;
        _clicks = again ? (byte)Math.Min(_clicks + 1, 255) : (byte)1;
        (_lastButton, _lastX, _lastY, _lastPressAt) = (button, x, y, timestamp);
    }

    // A notch is the OS's lines (WheelStep); a precision touchpad sends parts of one. Positive notches are away from
    // the user and to the right.
    private void OnWheel(float across, float away, nint lParam)
    {
        var at = new NativePoint { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
        Win32.ScreenToClient(_hwnd, &at); // the wheel's messages are in screen coordinates
        float scale = Scale;
        (int pixelWidth, int pixelHeight) = PixelSize;
        float acrossPixels = WheelStep.NotchPixels(s_wheelChars, pixelWidth / scale);
        float downPixels = WheelStep.NotchPixels(s_wheelLines, pixelHeight / scale);
        Enqueue(new PlatformEvent
        {
            Kind = PlatformEventKind.Wheel,
            WindowId = Id,
            X = at.X / scale,
            Y = at.Y / scale,
            DeltaX = across * acrossPixels,
            DeltaY = -away * downPixels,
            Modifiers = Win32Keys.Modifiers(),
            Timestamp = MessageTimestamp(),
        });
    }

    private void OnTouch(nint wParam, nint lParam)
    {
        const uint Move = 1, Down = 2, Up = 4; // TOUCHEVENTF_
        int count = Math.Min((int)(wParam & 0xFFFF), _touches.Length);
        fixed (TouchInput* inputs = _touches)
        {
            if (Win32.GetTouchInputInfo(lParam, (uint)count, inputs, sizeof(TouchInput)) == 0)
            {
                return;
            }
        }

        float scale = Scale;
        long timestamp = MessageTimestamp();
        for (int i = 0; i < count; i++)
        {
            ref TouchInput touch = ref _touches[i];
            bool first = (touch.Flags & Down) != 0 && !_touching;
            if (!first && !(_touching && touch.Id == _touchFinger))
            {
                continue;
            }

            PlatformEventKind kind = PlatformEventKind.TouchCancel;
            if ((touch.Flags & Down) != 0)
            {
                kind = PlatformEventKind.TouchDown;
            }
            else if ((touch.Flags & Up) != 0)
            {
                kind = PlatformEventKind.TouchUp;
            }
            else if ((touch.Flags & Move) != 0)
            {
                kind = PlatformEventKind.TouchMove;
            }

            _touching = kind is PlatformEventKind.TouchDown or PlatformEventKind.TouchMove;
            _touchFinger = touch.Id;
            var at = new NativePoint { X = touch.X / 100, Y = touch.Y / 100 };
            Win32.ScreenToClient(_hwnd, &at);
            Enqueue(new PlatformEvent
            {
                Kind = kind,
                WindowId = Id,
                X = at.X / scale,
                Y = at.Y / scale,
                Timestamp = timestamp,
            });
        }

        Win32.CloseTouchInputHandle(lParam);
    }

    /// <summary>
    /// A key pressed in a window of the system's in this one (a web page) that the app binds: it goes to the app as if
    /// pressed here.
    /// </summary>
    internal void TakeKey(nint virtualKey, nint lParam) => OnKey(MessageKeyDown, virtualKey, lParam);

    private void OnKey(uint message, nint wParam, nint lParam)
    {
        int key = Win32Keys.FromVirtualKey((int)wParam, lParam);
        if (key == 0)
        {
            return;
        }

        bool down = message is MessageKeyDown or MessageSystemKeyDown;
        Enqueue(new PlatformEvent
        {
            Kind = down ? PlatformEventKind.KeyDown : PlatformEventKind.KeyUp,
            WindowId = Id,
            Key = key,
            Repeat = down && (lParam & (1 << 30)) != 0,
            Modifiers = Win32Keys.Modifiers(),
            Timestamp = MessageTimestamp(),
        });
    }

    // A typed character, while text input is on: the control characters are keys, not text.
    private void OnChar(char character)
    {
        if (!_textInput || character < 0x20 || character == 0x7F)
        {
            return;
        }

        if (char.IsHighSurrogate(character))
        {
            _highSurrogate = character;
            return;
        }

        long timestamp = MessageTimestamp();
        if (char.IsLowSurrogate(character) && _highSurrogate != 0)
        {
            ReadOnlySpan<char> pair = [_highSurrogate, character];
            _highSurrogate = '\0';
            EnqueueText(PlatformEventKind.TextInput, pair, timestamp);
            return;
        }

        _highSurrogate = '\0';
        EnqueueText(PlatformEventKind.TextInput, new ReadOnlySpan<char>(in character), timestamp);
    }

    // The IME's composition changed, or it committed text.
    private void OnComposition(nint lParam)
    {
        const uint CompositionText = 0x0008; // GCS_COMPSTR
        const uint CursorPosition = 0x0080; // GCS_CURSORPOS
        const uint ResultText = 0x0800; // GCS_RESULTSTR
        nint context = Win32.ImmGetContext(_hwnd);
        if (context == 0)
        {
            return;
        }

        long timestamp = Stopwatch.GetTimestamp();
        try
        {
            if ((lParam & ResultText) != 0)
            {
                int length = ReadComposition(context, ResultText);
                EnqueueText(PlatformEventKind.TextInput, _composition.AsSpan(0, length), timestamp);
            }

            if ((lParam & CompositionText) != 0)
            {
                int length = ReadComposition(context, CompositionText);
                int cursor = (lParam & CursorPosition) != 0
                    ? Win32.ImmGetCompositionStringW(context, CursorPosition, null, 0)
                    : -1;
                var editing = new PlatformEvent
                {
                    Kind = PlatformEventKind.TextEditing,
                    WindowId = Id,
                    Timestamp = timestamp,
                };
                editing.SetText(_composition.AsSpan(0, length));
                editing.EditCursor = cursor >= 0 && cursor <= editing.TextLength ? cursor : -1;
                Enqueue(editing);
            }
        }
        finally
        {
            Win32.ImmReleaseContext(_hwnd, context);
        }
    }

    // The composition's text or its result, in UTF-16 units, into _composition.
    private int ReadComposition(nint context, uint which)
    {
        int bytes = Win32.ImmGetCompositionStringW(context, which, null, 0);
        if (bytes <= 0)
        {
            return 0;
        }

        if (_composition.Length * 2 < bytes)
        {
            _composition = new char[Math.Max(_composition.Length * 2, bytes / 2)];
        }

        fixed (char* buffer = _composition)
        {
            bytes = Win32.ImmGetCompositionStringW(context, which, buffer, (uint)(_composition.Length * 2));
        }

        return Math.Max(0, bytes / 2);
    }

    /// <inheritdoc/>
    public void StartTextInput()
    {
        const uint Default = 0x10; // IACE_DEFAULT: the window's own input context back
        _textInput = true;
        Win32.ImmAssociateContextEx(_hwnd, 0, Default);
    }

    /// <inheritdoc/>
    public void StopTextInput()
    {
        const uint CompositionDone = 0x0015; // NI_COMPOSITIONSTR
        const uint Cancel = 0x0004; // CPS_CANCEL
        _textInput = false;
        nint context = Win32.ImmGetContext(_hwnd);
        if (context != 0)
        {
            Win32.ImmNotifyIME(context, CompositionDone, Cancel, 0);
            Win32.ImmReleaseContext(_hwnd, context);
        }

        Win32.ImmAssociateContextEx(_hwnd, 0, 0); // no IME while no field takes text
    }

    /// <inheritdoc/>
    public void SetTextInputArea(RectF area, float caretX)
    {
        const uint Point = 0x0002; // CFS_POINT
        const uint Exclude = 0x0080; // CFS_EXCLUDE
        nint context = Win32.ImmGetContext(_hwnd);
        if (context == 0)
        {
            return;
        }

        float scale = Scale;
        var rect = new NativeRect
        {
            Left = (int)MathF.Floor(area.X * scale),
            Top = (int)MathF.Floor(area.Y * scale),
            Right = (int)MathF.Ceiling((area.X + area.Width) * scale),
            Bottom = (int)MathF.Ceiling((area.Y + area.Height) * scale),
        };
        var caret = new NativePoint { X = rect.Left + (int)MathF.Round(caretX * scale), Y = rect.Top };
        var composition = new CompositionForm { Style = Point, Current = caret, Area = rect };
        Win32.ImmSetCompositionWindow(context, &composition);
        // The candidate list beside the field, never over it.
        var candidates = new CandidateForm { Style = Exclude, Current = caret, Area = rect };
        Win32.ImmSetCandidateWindow(context, &candidates);
        Win32.ImmReleaseContext(_hwnd, context);
    }

    // The pointer's shape, the same over every window.
    private static PointerCursor s_cursor;
    private const nint CursorArrow = 32512;

    private static nint CursorHandle(PointerCursor cursor) => Win32.LoadCursorW(0, cursor switch
    {
        PointerCursor.Text => 32513,
        PointerCursor.Wait => 32514,
        PointerCursor.Crosshair => 32515,
        PointerCursor.ResizeDiagonalDown => 32642,
        PointerCursor.ResizeDiagonalUp => 32643,
        PointerCursor.ResizeHorizontal => 32644,
        PointerCursor.ResizeVertical => 32645,
        PointerCursor.Grabbing or PointerCursor.Move => 32646,
        PointerCursor.NotAllowed => 32648,
        PointerCursor.Pointer or PointerCursor.Grab => 32649,
        PointerCursor.Progress => 32650,
        _ => CursorArrow,
    });

    /// <inheritdoc/>
    public void SetCursor(PointerCursor cursor)
    {
        if (cursor == s_cursor)
        {
            return;
        }

        s_cursor = cursor;
        Win32.SetCursor(CursorHandle(cursor)); // the app asks while the pointer is over it
    }

    /// <inheritdoc/>
    public void SetClipboardText(ReadOnlySpan<char> text) => Win32Clipboard.Set(_hwnd, text, []);

    /// <inheritdoc/>
    public void SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html) =>
        Win32Clipboard.Set(_hwnd, text, html);

    /// <inheritdoc/>
    public int GetClipboardText(ref char[] buffer) => Win32Clipboard.GetText(_hwnd, ref buffer);

    /// <inheritdoc/>
    public int GetClipboardHtml(ref char[] buffer) => Win32Clipboard.GetHtml(_hwnd, ref buffer);
}
