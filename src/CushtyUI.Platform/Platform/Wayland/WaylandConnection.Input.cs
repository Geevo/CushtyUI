using System.Diagnostics;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.Wayland;

/// <summary>
/// The seat: the pointer, the keyboard (its keymap read with xkbcommon, its repeat done here as Wayland leaves it to
/// the client), touch, the cursor's shape and text input (text-input-v3, for an input method).
/// </summary>
internal static unsafe partial class WaylandConnection
{
    public static nint Pointer, Keyboard, Touch, CursorDevice, TextInput;

    // The serials input carried: the last press (a move or resize names it), the pointer's entry (the cursor's
    // shape names it), and the last press or key (the clipboard's selection names it).
    public static uint PressSerial, EnterSerial, InputSerial;
    public static bool LeftHeld;

    private static WaylandWindow? s_pointerFocus, s_keyboardFocus;

    /// <summary>The surface of the window that has the keyboard; 0 for none of ours.</summary>
    public static nint FocusedSurface => s_keyboardFocus?.Surface ?? 0;

    /// <summary>The window in use: the one with the keyboard, else the one under the pointer; null for none.</summary>
    public static WaylandWindow? WindowInUse => s_keyboardFocus ?? s_pointerFocus;
    private static float s_pointerX, s_pointerY; // surface-local, logical
    // This pointer frame's scroll in notches: a wheel's (value120), else a touchpad's (axis, 10 a notch as SDL counts).
    private static float s_wheelX, s_wheelY, s_smoothX, s_smoothY;
    private static bool s_wheelDiscrete;
    private static PointerCursor s_cursor;

    // Double click: as SDL counts them, within 500 ms and 32 px of the last press of the same button.
    private const long ClickMs = 500;
    private const float ClickRadius = 32;
    private static long s_lastClick;
    private static float s_lastClickX, s_lastClickY;
    private static PointerButton s_lastClickButton;
    private static byte s_clicks;

    private static nint s_xkbContext, s_keymap, s_xkbState;
    private static KeyModifiers s_modifiers;
    private static int s_repeatRate = 25, s_repeatDelay = 400; // per second; ms
    private static uint s_repeatKey; // evdev code held and repeating, 0 for none
    private static long s_repeatNext;

    private static bool s_textInputWanted, s_textInputEnabled;
    private static string? s_preedit, s_commit;
    private static int s_preeditCursor;
    private static bool s_hadPreedit;

    private static void OnSeat(uint opcode, WlArgument* args)
    {
        if (opcode != 0)
        {
            return;
        }

        const uint HasPointer = 1, HasKeyboard = 2, HasTouch = 4;
        uint capabilities = args[0].Unsigned;
        if ((capabilities & HasPointer) != 0 && Pointer == 0)
        {
            Pointer = Wl.Create(Seat, 0, WaylandProtocols.Pointer, [default]);
            Listen(Pointer, WaylandObject.Pointer);
            if (CursorShapeManager != 0)
            {
                CursorDevice = Wl.Create(
                    CursorShapeManager, 1, WaylandProtocols.CursorShapeDevice, [default, WlArgument.Of(Pointer)]);
            }
        }

        if ((capabilities & HasKeyboard) != 0 && Keyboard == 0)
        {
            Keyboard = Wl.Create(Seat, 1, WaylandProtocols.Keyboard, [default]);
            Listen(Keyboard, WaylandObject.Keyboard);
        }

        if ((capabilities & HasTouch) != 0 && Touch == 0)
        {
            Touch = Wl.Create(Seat, 2, WaylandProtocols.Touch, [default]);
            Listen(Touch, WaylandObject.Touch);
        }

        if (DataDeviceManager != 0 && DataDevice == 0)
        {
            DataDevice = Wl.Create(
                DataDeviceManager, 1, WaylandProtocols.DataDevice, [default, WlArgument.Of(Seat)]);
            Listen(DataDevice, WaylandObject.DataDevice);
        }

        if (PrimaryManager != 0 && PrimaryDevice == 0)
        {
            const uint GetDevice = 1;
            PrimaryDevice = Wl.Create(
                PrimaryManager, GetDevice, WaylandProtocols.PrimaryDevice, [default, WlArgument.Of(Seat)]);
            Listen(PrimaryDevice, WaylandObject.PrimaryDevice);
        }

        if (TextInputManager != 0 && TextInput == 0)
        {
            TextInput = Wl.Create(TextInputManager, 1, WaylandProtocols.TextInput, [default, WlArgument.Of(Seat)]);
            Listen(TextInput, WaylandObject.TextInput);
        }
    }

    private static void ForgetFocus(WaylandWindow window)
    {
        if (s_pointerFocus == window)
        {
            s_pointerFocus = null;
        }

        if (s_keyboardFocus == window)
        {
            s_keyboardFocus = null;
            s_repeatKey = 0;
        }
    }

    private static PlatformEvent Event(PlatformEventKind kind, WaylandWindow window) => new()
    {
        Kind = kind,
        WindowId = window.Id,
        Modifiers = s_modifiers,
        Timestamp = Stopwatch.GetTimestamp(),
    };

    internal static void OnPointer(uint opcode, WlArgument* args)
    {
        switch (opcode)
        {
            case 0: // enter(serial, surface, x, y)
                EnterSerial = args[0].Unsigned;
                s_pointerFocus = BySurface(args[1].Pointer);
                (s_pointerX, s_pointerY) = (args[2].Fixed, args[3].Fixed);
                ApplyCursor();
                PointerMoved();
                break;
            case 1: // leave
                if (s_pointerFocus != null)
                {
                    Enqueue(Event(PlatformEventKind.PointerLeave, s_pointerFocus));
                }

                s_pointerFocus = null;
                break;
            case 2: // motion(time, x, y)
                (s_pointerX, s_pointerY) = (args[1].Fixed, args[2].Fixed);
                PointerMoved();
                break;
            case 3: // button(serial, time, button, state)
                OnButton(args[0].Unsigned, args[2].Unsigned, args[3].Unsigned == 1);
                break;
            case 4: // axis(time, axis, value)
                AddSmooth(args[1].Unsigned, args[2].Fixed / 10f);
                break;
            case 5: // frame
                SendWheel();
                break;
            case 9: // axis_value120(axis, value)
                s_wheelDiscrete = true;
                AddWheel(args[0].Unsigned, args[1].Int / 120f);
                break;
            default:
                break;
        }

        if (opcode == 4 && Wl.wl_proxy_get_version(Pointer) < 5)
        {
            SendWheel(); // no frames before version 5
        }
    }

    private static void AddSmooth(uint axis, float notches)
    {
        if (axis == 0)
        {
            s_smoothY += notches;
        }
        else
        {
            s_smoothX += notches;
        }
    }

    private static void AddWheel(uint axis, float notches)
    {
        if (axis == 0)
        {
            s_wheelY += notches;
        }
        else
        {
            s_wheelX += notches;
        }
    }

    private static void SendWheel()
    {
        if (!s_wheelDiscrete)
        {
            (s_wheelX, s_wheelY) = (s_smoothX, s_smoothY);
        }

        if ((s_wheelX != 0 || s_wheelY != 0) && s_pointerFocus is { } window)
        {
            (float x, float y) = window.ToWindow(s_pointerX, s_pointerY);
            (float across, float down) = window.WheelSteps;
            PlatformEvent wheel = Event(PlatformEventKind.Wheel, window);
            wheel.X = x;
            wheel.Y = y;
            wheel.DeltaX = s_wheelX * across;
            wheel.DeltaY = s_wheelY * down;
            Enqueue(wheel);
        }

        (s_wheelX, s_wheelY, s_smoothX, s_smoothY, s_wheelDiscrete) = (0, 0, 0, 0, false);
    }

    private static void PointerMoved()
    {
        if (s_pointerFocus is not { } window)
        {
            return;
        }

        (float x, float y) = window.ToWindow(s_pointerX, s_pointerY);
        PlatformEvent move = Event(PlatformEventKind.PointerMove, window);
        move.X = x;
        move.Y = y;
        Enqueue(move);
        window.PointerAt(x, y);
    }

    private static void OnButton(uint serial, uint button, bool down)
    {
        const uint Left = 0x110, Right = 0x111, Middle = 0x112, Side = 0x113, Extra = 0x114;
        if (s_pointerFocus is not { } window)
        {
            return;
        }

        PointerButton which = button switch
        {
            Left => PointerButton.Left,
            Right => PointerButton.Right,
            Middle => PointerButton.Middle,
            Side => PointerButton.Back,
            Extra => PointerButton.Forward,
            _ => PointerButton.None,
        };
        if (which == PointerButton.None)
        {
            return;
        }

        InputSerial = serial;
        if (which == PointerButton.Left)
        {
            LeftHeld = down;
            if (down)
            {
                PressSerial = serial;
            }
        }

        (float x, float y) = window.ToWindow(s_pointerX, s_pointerY);
        if (down && which == PointerButton.Left && window.BeginResizeAt(x, y))
        {
            return; // the frame's edge: the compositor resizes the window
        }

        PlatformEvent press = Event(down ? PlatformEventKind.PointerDown : PlatformEventKind.PointerUp, window);
        press.X = x;
        press.Y = y;
        press.Button = which;
        if (down)
        {
            KeyText.ForgetSequence(); // a press may move the caret or the focus
            long now = Stopwatch.GetTimestamp();
            bool again = which == s_lastClickButton && now - s_lastClick < ClickMs * Stopwatch.Frequency / 1000
                && MathF.Abs(x - s_lastClickX) <= ClickRadius && MathF.Abs(y - s_lastClickY) <= ClickRadius;
            s_clicks = again ? (byte)Math.Min(s_clicks + 1, 255) : (byte)1;
            (s_lastClick, s_lastClickX, s_lastClickY, s_lastClickButton) = (now, x, y, which);
        }

        press.Clicks = s_clicks;
        Enqueue(press);
    }

    /// <summary>The cursor over the app's windows, from the next time it enters if it isn't over one.</summary>
    public static void SetCursor(PointerCursor cursor)
    {
        if (cursor != s_cursor)
        {
            s_cursor = cursor;
            ApplyCursor();
        }
    }

    // The frame's edges show their own resize cursors while the pointer is over them.
    private static PointerCursor s_edgeCursor;

    public static void SetEdgeCursor(PointerCursor cursor)
    {
        if (cursor != s_edgeCursor)
        {
            s_edgeCursor = cursor;
            ApplyCursor();
        }
    }

    /// <summary>The desktop's cursors, made only where the compositor has no cursor shapes.</summary>
    internal static WaylandCursorTheme? CursorTheme;

    /// <summary>A window's scale changed: a theme's cursor over it is drawn for the new one.</summary>
    public static void ScaleChanged(WaylandWindow window)
    {
        if (CursorShapeManager == 0 && s_pointerFocus == window)
        {
            ApplyCursor();
        }
    }

    private static void ApplyCursor()
    {
        if (s_pointerFocus is not { } window)
        {
            return;
        }

        PointerCursor cursor = s_edgeCursor != PointerCursor.Default ? s_edgeCursor : s_cursor;
        if (CursorShapeManager == 0)
        {
            CursorTheme ??= new WaylandCursorTheme();
            CursorTheme.Show(cursor, window.Scale, EnterSerial);
            return;
        }

        if (CursorDevice == 0)
        {
            return;
        }

        uint shape = cursor switch
        {
            PointerCursor.Text => 9,
            PointerCursor.ResizeHorizontal => 26,
            PointerCursor.ResizeVertical => 27,
            PointerCursor.Pointer => 4,
            PointerCursor.Grab => 16,
            PointerCursor.Grabbing => 17,
            PointerCursor.Move => 13,
            PointerCursor.Crosshair => 8,
            PointerCursor.NotAllowed => 15,
            PointerCursor.ResizeDiagonalDown => 29,
            PointerCursor.ResizeDiagonalUp => 28,
            PointerCursor.Wait => 6,
            PointerCursor.Progress => 5,
            _ => 1,
        };
        Wl.Request(CursorDevice, 1, [WlArgument.Of(EnterSerial), WlArgument.Of(shape)]);
    }

    internal static void OnKeyboard(uint opcode, WlArgument* args)
    {
        switch (opcode)
        {
            case 0: // keymap(format, fd, size)
                ReadKeymap(args[0].Unsigned, args[1].Int, args[2].Unsigned);
                break;
            case 1: // enter(serial, surface, keys)
                s_keyboardFocus = BySurface(args[1].Pointer);
                KeyText.ForgetSequence();
                if (s_keyboardFocus != null)
                {
                    Enqueue(Event(PlatformEventKind.Activated, s_keyboardFocus));
                    UpdateTextInput();
                }

                break;
            case 2: // leave
                if (s_keyboardFocus != null)
                {
                    Enqueue(Event(PlatformEventKind.Deactivated, s_keyboardFocus));
                }

                s_keyboardFocus = null;
                s_repeatKey = 0;
                UpdateTextInput();
                break;
            case 3: // key(serial, time, key, state)
                InputSerial = args[0].Unsigned;
                OnKey(args[2].Unsigned, args[3].Unsigned == 1, repeat: false);
                break;
            case 4: // modifiers(serial, depressed, latched, locked, group)
                if (s_xkbState != 0)
                {
                    Xkb.xkb_state_update_mask(
                        s_xkbState, args[1].Unsigned, args[2].Unsigned, args[3].Unsigned, 0, 0, args[4].Unsigned);
                    (Xkb.Depressed, Xkb.Latched, Xkb.Locked, Xkb.Group) =
                        (args[1].Unsigned, args[2].Unsigned, args[3].Unsigned, args[4].Unsigned);
                    s_modifiers = ReadModifiers();
                }

                break;
            case 5: // repeat_info(rate, delay)
                (s_repeatRate, s_repeatDelay) = (args[0].Int, args[1].Int);
                break;
            default:
                break;
        }
    }

    private static void ReadKeymap(uint format, int fd, uint size)
    {
        const int TextV1 = 1, ReadOnly = 1, Private = 2;
        if (format != TextV1)
        {
            Libc.close(fd);
            return;
        }

        nint map = Libc.mmap(0, size, ReadOnly, Private, fd, 0);
        Libc.close(fd);
        if (map == -1)
        {
            return;
        }

        if (s_xkbContext == 0)
        {
            s_xkbContext = Xkb.xkb_context_new(0);
        }

        nint keymap = Xkb.xkb_keymap_new_from_string(s_xkbContext, (byte*)map, TextV1, 0);
        Libc.munmap(map, size);
        if (keymap == 0)
        {
            return;
        }

        if (s_xkbState != 0)
        {
            Xkb.xkb_state_unref(s_xkbState);
            Xkb.xkb_keymap_unref(s_keymap);
        }

        s_keymap = keymap;
        s_xkbState = Xkb.xkb_state_new(keymap);
        Xkb.Use(keymap);
    }

    private static KeyModifiers ReadModifiers()
    {
        const int Effective = 8; // XKB_STATE_MODS_EFFECTIVE
        KeyModifiers modifiers = KeyModifiers.None;
        if (Xkb.xkb_state_mod_name_is_active(s_xkbState, (byte*)Name("Shift"u8), Effective) > 0)
        {
            modifiers |= KeyModifiers.Shift;
        }

        if (Xkb.xkb_state_mod_name_is_active(s_xkbState, (byte*)Name("Control"u8), Effective) > 0)
        {
            modifiers |= KeyModifiers.Ctrl;
        }

        if (Xkb.xkb_state_mod_name_is_active(s_xkbState, (byte*)Name("Mod1"u8), Effective) > 0)
        {
            modifiers |= KeyModifiers.Alt;
        }

        if (Xkb.xkb_state_mod_name_is_active(s_xkbState, (byte*)Name("Mod4"u8), Effective) > 0)
        {
            modifiers |= KeyModifiers.Meta;
        }

        return modifiers;
    }

    // A literal's bytes, null-terminated as C# keeps u8 literals.
    private static nint Name(ReadOnlySpan<byte> name)
    {
        fixed (byte* pointer = name)
        {
            return (nint)pointer;
        }
    }

    internal static void OnKey(uint evdev, bool down, bool repeat)
    {
        if (s_keyboardFocus is not { } window)
        {
            return;
        }

        uint xkbKey = evdev + 8;
        int key = LinuxKeys.Fixed(evdev);
        if (key == 0 && s_keymap != 0)
        {
            uint* syms;
            uint layout = Xkb.xkb_state_key_get_layout(s_xkbState, xkbKey);
            int count = Xkb.xkb_keymap_key_get_syms_by_level(s_keymap, xkbKey, layout, 0, &syms);
            key = count > 0 ? LinuxKeys.FromCharacter(Xkb.xkb_keysym_to_utf32(syms[0])) : 0;
        }

        if (key != 0)
        {
            PlatformEvent keyEvent = Event(down ? PlatformEventKind.KeyDown : PlatformEventKind.KeyUp, window);
            keyEvent.Key = key;
            keyEvent.ScanCode = evdev;
            keyEvent.Repeat = repeat;
            Enqueue(keyEvent);
        }

        if (!down)
        {
            if (s_repeatKey == evdev)
            {
                s_repeatKey = 0;
            }

            return;
        }

        if (!repeat && s_keymap != 0 && Xkb.xkb_keymap_key_repeats(s_keymap, xkbKey) != 0 && s_repeatRate > 0)
        {
            s_repeatKey = evdev;
            s_repeatNext = Stopwatch.GetTimestamp() + (s_repeatDelay * Stopwatch.Frequency / 1000);
        }

        TypeText(window, xkbKey, repeat);
    }

    // The text a key types, while a field takes text and no Ctrl or Alt makes it a shortcut.
    private static void TypeText(WaylandWindow window, uint xkbKey, bool repeat)
    {
        if (!s_textInputWanted || s_xkbState == 0)
        {
            return;
        }

        bool shortcut = (s_modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt)) != 0;
        Span<char> text = stackalloc char[KeyText.MaxLength];
        int length = KeyText.Default.Read(s_xkbState, xkbKey, shortcut, repeat, text);
        EnqueueText(window, text[..length]);
    }

    private static void EnqueueText(WaylandWindow window, ReadOnlySpan<char> text)
    {
        for (int start = 0; start < text.Length;)
        {
            PlatformEvent typed = Event(PlatformEventKind.TextInput, window);
            start += Math.Max(1, typed.SetText(text[start..]));
            Enqueue(typed);
        }
    }

    private static long NextRepeat() => s_repeatKey == 0 ? long.MaxValue : s_repeatNext;

    private static void Repeat()
    {
        if (s_repeatKey == 0 || Stopwatch.GetTimestamp() < s_repeatNext)
        {
            return;
        }

        s_repeatNext += Stopwatch.Frequency / Math.Max(1, s_repeatRate);
        if (s_repeatNext < Stopwatch.GetTimestamp())
        {
            s_repeatNext = Stopwatch.GetTimestamp() + (Stopwatch.Frequency / Math.Max(1, s_repeatRate));
        }

        OnKey(s_repeatKey, down: true, repeat: true);
    }

    private static int s_touchId = -1;

    private static void OnTouch(uint opcode, WlArgument* args)
    {
        switch (opcode)
        {
            // down(serial, time, surface, id, x, y)
            case 0 when s_touchId < 0 && BySurface(args[2].Pointer) is { } window:
                s_touchId = args[3].Int;
                KeyText.ForgetSequence();
                s_pointerFocus ??= window;
                Touched(PlatformEventKind.TouchDown, window, args[4].Fixed, args[5].Fixed);
                break;
            case 1 when args[2].Int == s_touchId && s_pointerFocus is { } window: // up(serial, time, id)
                s_touchId = -1;
                Touched(PlatformEventKind.TouchUp, window, s_touchX, s_touchY);
                break;
            case 2 when args[1].Int == s_touchId && s_pointerFocus is { } window: // motion(time, id, x, y)
                Touched(PlatformEventKind.TouchMove, window, args[2].Fixed, args[3].Fixed);
                break;
            case 4 when s_touchId >= 0 && s_pointerFocus is { } window: // cancel
                s_touchId = -1;
                Touched(PlatformEventKind.TouchCancel, window, s_touchX, s_touchY);
                break;
            default:
                break;
        }
    }

    private static float s_touchX, s_touchY;

    private static void Touched(PlatformEventKind kind, WaylandWindow window, float surfaceX, float surfaceY)
    {
        (s_touchX, s_touchY) = (surfaceX, surfaceY);
        (float x, float y) = window.ToWindow(surfaceX, surfaceY);
        PlatformEvent touch = Event(kind, window);
        touch.X = x;
        touch.Y = y;
        Enqueue(touch);
    }

    /// <summary>A field takes text: keys type it, and an input method may compose it.</summary>
    public static void SetTextInput(bool wanted)
    {
        s_textInputWanted = wanted;
        KeyText.ForgetSequence();
        UpdateTextInput();
    }

    private static void UpdateTextInput()
    {
        bool enable = s_textInputWanted && s_keyboardFocus != null && TextInput != 0;
        if (enable == s_textInputEnabled)
        {
            return;
        }

        s_textInputEnabled = enable;
        Wl.Request(TextInput, enable ? 1u : 2u); // enable or disable
        Wl.Request(TextInput, 7); // commit
    }

    /// <summary>Where the caret is, in the window's logical px, for the input method's candidates.</summary>
    public static void SetTextInputArea(WaylandWindow window, RectF area)
    {
        if (!s_textInputEnabled || s_keyboardFocus != window)
        {
            return;
        }

        (float x, float y) = window.ToSurface(area.X, area.Y);
        Wl.Request(TextInput, 6,
        [
            WlArgument.Of((int)x), WlArgument.Of((int)y),
            WlArgument.Of(Math.Max(1, (int)area.Width)), WlArgument.Of(Math.Max(1, (int)area.Height)),
        ]);
        Wl.Request(TextInput, 7);
    }

    internal static void OnTextInput(uint opcode, WlArgument* args)
    {
        switch (opcode)
        {
            case 2: // preedit_string(text, cursor_begin, cursor_end), in bytes
                s_preedit = Wl.Text((byte*)args[0].Pointer);
                s_preeditCursor = args[1].Int;
                break;
            case 3: // commit_string(text)
                s_commit = Wl.Text((byte*)args[0].Pointer);
                break;
            case 5: // done: apply what came before it
                ApplyTextInput();
                break;
            default:
                break;
        }
    }

    private static void ApplyTextInput()
    {
        if (s_keyboardFocus is not { } window)
        {
            (s_preedit, s_commit) = (null, null);
            return;
        }

        EnqueueText(window, s_commit);
        string preedit = s_preedit ?? "";
        if (preedit.Length > 0 || s_commit is { Length: > 0 })
        {
            KeyText.ForgetSequence(); // the input method composes, and takes the keys a sequence here would wait for
        }

        if (preedit.Length == 0 && !s_hadPreedit)
        {
            s_commit = null;
            return;
        }

        s_hadPreedit = preedit.Length > 0;
        PlatformEvent editing = Event(PlatformEventKind.TextEditing, window);
        editing.SetText(preedit);
        // The cursor comes in UTF-8 bytes; the app counts UTF-16.
        int cursor = s_preeditCursor < 0
            ? -1
            : System.Text.Encoding.UTF8.GetCharCount(
                System.Text.Encoding.UTF8.GetBytes(preedit).AsSpan(0, Math.Min(s_preeditCursor,
                    System.Text.Encoding.UTF8.GetByteCount(preedit))));
        editing.EditCursor = cursor;
        Enqueue(editing);
        (s_preedit, s_commit) = (null, null);
    }
}
