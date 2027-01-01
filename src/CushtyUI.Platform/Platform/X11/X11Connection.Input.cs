using System.Diagnostics;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.X11;

/// <summary>
/// Keys (the server's keymap through xkbcommon-x11, its key repeat told from a release and a press at the same
/// time), the pointer (XInput 2 where the server has it, for smooth scrolling and fractional positions; the core
/// events where not), focus and the pointer's cursor.
/// </summary>
internal static unsafe partial class X11Connection
{
    private static X11Window? s_pointerFocus, s_keyboardFocus;
    private static KeyModifiers s_modifiers;
    private static nint s_xkbContext, s_keymap, s_xkbState;
    private static int s_keyboardDevice = -1;

    // XKB's events' code (0 without it): a client using XKB gets these, not core MappingNotify, as its keymap changes.
    private static byte s_xkbEvent;
    private static bool s_textInputWanted;

    // The last press's point on the screen (physical px), for the window manager to move or resize from.
    public static int PressRootX, PressRootY;

    /// <summary>The left button is held (pressed in one of the app's windows, not released yet).</summary>
    public static bool LeftHeld { get; private set; }

    private static float s_pointerX, s_pointerY; // physical px in the window under the pointer
    private static byte s_clicks;
    private static long s_lastClick;
    private static float s_lastClickX, s_lastClickY;
    private static PointerButton s_lastClickButton;
    private const int ClickMs = 400;
    private const float ClickRadius = 4;

    // XInput 2: its opcode (0 without it), and each device's scroll valuators, number to (vertical, increment).
    private static byte s_inputOpcode;
    private static readonly Dictionary<(ushort Device, ushort Number), (bool Vertical, double Increment)> Scrolls = [];
    private static readonly Dictionary<(ushort Device, ushort Number), double> ScrollValues = [];
    private static readonly HashSet<ushort> SmoothDevices = [];

    private static void SetUpInput()
    {
        try
        {
            ushort major, minor;
            byte baseEvent, baseError;
            if (Xcb.xkb_x11_setup_xkb_extension(Connection, 1, 0, 0, &major, &minor, &baseEvent, &baseError) == 1)
            {
                s_keyboardDevice = Xcb.xkb_x11_get_core_keyboard_device_id(Connection);
                s_xkbEvent = baseEvent;
                const ushort NewKeyboard = 1, Map = 2, AllMapParts = 0xFF;
                Xcb.xcb_xkb_select_events(
                    Connection, (ushort)s_keyboardDevice, NewKeyboard | Map, 0, NewKeyboard | Map, AllMapParts,
                    AllMapParts, null);
                ReadKeymap();
            }
        }
        catch (DllNotFoundException)
        {
            Console.Error.WriteLine("[cushtyui] no libxkbcommon-x11: keys type no text");
        }

        SetUpXInput();
    }

    internal static void ReadKeymap()
    {
        if (s_keyboardDevice < 0)
        {
            return;
        }

        if (s_xkbContext == 0)
        {
            s_xkbContext = Xkb.xkb_context_new(0);
        }

        nint keymap = Xcb.xkb_x11_keymap_new_from_device(s_xkbContext, Connection, s_keyboardDevice, 0);
        if (keymap != 0)
        {
            UseKeymap(keymap, Xcb.xkb_x11_state_new_from_device(keymap, Connection, s_keyboardDevice));
        }
    }

    internal static void UseKeymap(nint keymap, nint state)
    {
        if (s_xkbState != 0)
        {
            Xkb.xkb_state_unref(s_xkbState);
            Xkb.xkb_keymap_unref(s_keymap);
        }

        s_keymap = keymap;
        s_xkbState = state;
        Xkb.Use(keymap);
    }

    // XInput 2.1 or later: smooth scrolling. Its events are selected on each window (SelectXInput).
    private static void SetUpXInput()
    {
        if (Xcb.InputExtension == 0 || Xcb.InputQueryVersion == null || Xcb.InputSelectEvents == null)
        {
            return;
        }

        byte* extension = Xcb.xcb_get_extension_data(Connection, Xcb.InputExtension);
        const int PresentField = 8, OpcodeField = 9;
        if (extension == null || extension[PresentField] == 0)
        {
            return;
        }

        byte* version = Xcb.InputQueryVersionReply(Connection, Xcb.InputQueryVersion(Connection, 2, 2), null);
        if (version == null)
        {
            return;
        }

        const int MajorField = 8, MinorField = 10;
        bool scrolls = Xcb.U16(version, MajorField) > 2
            || (Xcb.U16(version, MajorField) == 2 && Xcb.U16(version, MinorField) >= 1);
        Libc.free(version);
        if (scrolls)
        {
            s_inputOpcode = extension[OpcodeField];
            ReadScrollClasses();
        }
    }

    // Every device's scroll valuators, from XIQueryDevice, and where each valuator is now: a scroll event's value is
    // where it got to, so without where it was the first event after this one would be lost.
    private static void ReadScrollClasses()
    {
        Scrolls.Clear();
        ScrollValues.Clear();
        SmoothDevices.Clear();
        const ushort AllDevices = 0;
        byte* reply = Xcb.InputQueryDeviceReply(Connection, Xcb.InputQueryDevice(Connection, AllDevices), null);
        if (reply == null)
        {
            return;
        }

        const int InfoCountField = 8, InfosStart = 32, InfoHeader = 12, ValuatorClass = 2, ScrollClass = 3;
        byte* info = reply + InfosStart;
        for (int i = 0; i < Xcb.U16(reply, InfoCountField); i++)
        {
            ushort device = Xcb.U16(info, 0);
            int classCount = Xcb.U16(info, 6), nameLength = Xcb.U16(info, 8);
            byte* deviceClass = info + InfoHeader + ((nameLength + 3) & ~3);
            for (int j = 0; j < classCount; j++)
            {
                if (Xcb.U16(deviceClass, 0) == ValuatorClass)
                {
                    const int NumberField = 6, ValueField = 28;
                    ScrollValues[(device, Xcb.U16(deviceClass, NumberField))] = Fixed3232(deviceClass + ValueField);
                }
                else if (Xcb.U16(deviceClass, 0) == ScrollClass)
                {
                    const int NumberField = 6, ScrollTypeField = 8, IncrementField = 16, Vertical = 1;
                    double increment = Fixed3232(deviceClass + IncrementField);
                    if (increment != 0)
                    {
                        bool vertical = Xcb.U16(deviceClass, ScrollTypeField) == Vertical;
                        ushort number = Xcb.U16(deviceClass, NumberField);
                        Scrolls[(device, number)] = (vertical, increment);
                        SmoothDevices.Add(device);
                        if (Tracing)
                        {
                            Trace($"device {device} scrolls with valuator {number}, vertical {vertical}, {increment}");
                        }
                    }
                }

                deviceClass += Xcb.U16(deviceClass, 2) * 4;
            }

            info = deviceClass;
        }

        Libc.free(reply);
    }

    private static double Fixed3232(byte* value) => Xcb.I32(value, 0) + (Xcb.U32(value, 4) / 4294967296.0);

    /// <summary>Asks for XInput 2's pointer events on a window (motion, buttons, device changes), where it's there.
    /// </summary>
    public static void SelectXInput(uint window)
    {
        if (s_inputOpcode == 0)
        {
            return;
        }

        const ushort AllMasterDevices = 1;
        const uint DeviceChanged = 1 << 1, ButtonPressBit = 1 << 4, ButtonReleaseBit = 1 << 5, Motion = 1 << 6;
        uint* mask = stackalloc uint[2];
        ((ushort*)mask)[0] = AllMasterDevices;
        ((ushort*)mask)[1] = 1; // one 32-bit word of mask follows
        mask[1] = DeviceChanged | ButtonPressBit | ButtonReleaseBit | Motion;
        Xcb.InputSelectEvents(Connection, window, 1, mask);
    }

    public static void ForgetFocus(X11Window window)
    {
        if (s_pointerFocus == window)
        {
            s_pointerFocus = null;
        }

        if (s_keyboardFocus == window)
        {
            s_keyboardFocus = null;
        }
    }

    /// <summary>The window that has the keyboard, if it's one of the app's.</summary>
    public static X11Window? KeyboardFocus => s_keyboardFocus;

    private static PlatformEvent Event(PlatformEventKind kind, X11Window window) => new()
    {
        Kind = kind,
        WindowId = window.Id,
        Modifiers = s_modifiers,
        Timestamp = Stopwatch.GetTimestamp(),
    };

    /// <summary>The app's modifiers from an X11 event's state (core: Shift 1, Control 4, Mod1 8, Mod4 64).</summary>
    public static KeyModifiers ModifiersOf(uint state)
    {
        KeyModifiers modifiers = KeyModifiers.None;
        if ((state & 1) != 0)
        {
            modifiers |= KeyModifiers.Shift;
        }

        if ((state & 4) != 0)
        {
            modifiers |= KeyModifiers.Ctrl;
        }

        if ((state & 8) != 0)
        {
            modifiers |= KeyModifiers.Alt;
        }

        if ((state & 0x40) != 0)
        {
            modifiers |= KeyModifiers.Meta;
        }

        return modifiers;
    }

    // Core input events share a layout: detail at 1, time at 4, root at 8, the window at 12, the point on the root
    // at 20 and in the window at 24, and the modifiers' state at 28.
    private const int DetailField = 1, TimeField = 4, EventWindowField = 12, RootXField = 20, RootYField = 22;
    private const int EventXField = 24, EventYField = 26, StateField = 28;

    // Keys -------------------------------------------------------------------------------------------------------

    private static void OnKey(byte* xEvent, bool down)
    {
        uint keycode = xEvent[DetailField];
        uint time = Xcb.U32(xEvent, TimeField);
        LastTime = time;
        uint state = Xcb.U16(xEvent, StateField);
        s_modifiers = ModifiersOf(state);
        if (ByHandle(Xcb.U32(xEvent, EventWindowField)) is not { } window)
        {
            return;
        }

        if (!down)
        {
            // The server repeats a held key as a release and a press at the same time: one repeated press here.
            byte* next = Xcb.xcb_poll_for_event(Connection);
            bool repeat = next != null && (next[0] & 0x7F) == KeyPress && next[DetailField] == keycode
                && Xcb.U32(next, TimeField) == time;
            if (repeat)
            {
                Libc.free(next);
                Key(window, keycode, state, down: true, repeat: true);
                return;
            }

            s_lookahead = next;
        }

        Key(window, keycode, state, down, repeat: false);
    }

    internal static void Key(X11Window window, uint keycode, uint state, bool down, bool repeat)
    {
        const uint ModifierBits = 0xFF;
        Xkb.Depressed = state & ModifierBits; // X's modifiers are the keymap's first eight
        Xkb.Group = (state >> 13) & 3;
        int key = keycode >= 8 ? LinuxKeys.Fixed(keycode - 8) : 0; // X's keycodes are Linux's plus 8
        if (key == 0 && s_keymap != 0)
        {
            uint* syms;
            uint layout = Xkb.xkb_state_key_get_layout(s_xkbState, keycode);
            int count = Xkb.xkb_keymap_key_get_syms_by_level(s_keymap, keycode, layout, 0, &syms);
            key = count > 0 ? LinuxKeys.FromCharacter(Xkb.xkb_keysym_to_utf32(syms[0])) : 0;
        }

        if (key != 0)
        {
            PlatformEvent keyEvent = Event(down ? PlatformEventKind.KeyDown : PlatformEventKind.KeyUp, window);
            keyEvent.Key = key;
            keyEvent.ScanCode = keycode >= 8 ? keycode - 8 : 0;
            keyEvent.Repeat = repeat;
            Enqueue(keyEvent);
        }

        if (down)
        {
            TypeText(window, keycode, state, repeat);
        }
    }

    // The text a key types, while a field takes text and no Ctrl or Alt makes it a shortcut.
    private static void TypeText(X11Window window, uint keycode, uint state, bool repeat)
    {
        if (!s_textInputWanted || s_xkbState == 0)
        {
            return;
        }

        // The event's state is the modifiers and the layout group as the key was pressed.
        const uint ModifierBits = 0xFF;
        uint group = (state >> 13) & 3;
        Xkb.xkb_state_update_mask(s_xkbState, state & ModifierBits, 0, 0, 0, 0, group);
        bool shortcut = (s_modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt)) != 0;
        Span<char> text = stackalloc char[KeyText.MaxLength];
        int length = KeyText.Default.Read(s_xkbState, keycode, shortcut, repeat, text);
        for (int start = 0; start < length;)
        {
            PlatformEvent typed = Event(PlatformEventKind.TextInput, window);
            start += Math.Max(1, typed.SetText(text[start..length]));
            Enqueue(typed);
        }
    }

    /// <summary>A field takes text: keys type it.</summary>
    public static void SetTextInput(bool wanted)
    {
        s_textInputWanted = wanted;
        KeyText.ForgetSequence();
    }

    private static void OnFocus(byte* xEvent, bool focusIn)
    {
        const int DetailInferior = 2, DetailPointer = 5, ModeField = 8, ModeGrab = 1;
        int detail = xEvent[DetailField];
        if (detail is DetailInferior or DetailPointer || ByHandle(Xcb.U32(xEvent, 4)) is not { } window)
        {
            return;
        }

        if (!focusIn && xEvent[ModeField] == ModeGrab)
        {
            return; // the window manager took the keyboard for a moment (a move, the task switcher's first press)
        }

        if (focusIn && s_keyboardFocus != window)
        {
            s_keyboardFocus = window;
            KeyText.ForgetSequence();
            Enqueue(Event(PlatformEventKind.Activated, window));
        }
        else if (!focusIn && s_keyboardFocus == window)
        {
            s_keyboardFocus = null;
            Enqueue(Event(PlatformEventKind.Deactivated, window));
        }
    }

    // The pointer: core events --------------------------------------------------------------------------------

    private static void OnCrossing(byte* xEvent, bool enter)
    {
        LastTime = Xcb.U32(xEvent, TimeField);
        if (ByHandle(Xcb.U32(xEvent, EventWindowField)) is not { } window)
        {
            return;
        }

        if (enter)
        {
            s_pointerFocus = window;
            if (s_inputOpcode != 0)
            {
                ReadScrollClasses(); // the valuators moved on while the pointer was elsewhere
            }

            ApplyCursor();
            PointerMoved(window, Xcb.I16(xEvent, EventXField), Xcb.I16(xEvent, EventYField));
        }
        else if (s_pointerFocus == window && !LeftHeld)
        {
            Enqueue(Event(PlatformEventKind.PointerLeave, window));
            s_pointerFocus = null;
        }
    }

    private static void OnMotion(byte* xEvent)
    {
        LastTime = Xcb.U32(xEvent, TimeField);
        s_modifiers = ModifiersOf(Xcb.U16(xEvent, StateField));
        if (ByHandle(Xcb.U32(xEvent, EventWindowField)) is { } window)
        {
            PointerMoved(window, Xcb.I16(xEvent, EventXField), Xcb.I16(xEvent, EventYField));
        }
    }

    private static void OnButton(byte* xEvent, bool down)
    {
        LastTime = Xcb.U32(xEvent, TimeField);
        s_modifiers = ModifiersOf(Xcb.U16(xEvent, StateField));
        if (ByHandle(Xcb.U32(xEvent, EventWindowField)) is not { } window)
        {
            return;
        }

        (PressRootX, PressRootY) = (Xcb.I16(xEvent, RootXField), Xcb.I16(xEvent, RootYField));
        (s_pointerX, s_pointerY) = (Xcb.I16(xEvent, EventXField), Xcb.I16(xEvent, EventYField));
        Button(window, xEvent[DetailField], down, smoothSource: false);
    }

    private static void PointerMoved(X11Window window, float x, float y)
    {
        s_pointerFocus = window;
        (s_pointerX, s_pointerY) = (x, y);
        (float windowX, float windowY) = window.ToWindow(x, y);
        PlatformEvent move = Event(PlatformEventKind.PointerMove, window);
        move.X = windowX;
        move.Y = windowY;
        Enqueue(move);
        window.PointerAt(windowX, windowY);
    }

    /// <summary>
    /// A button pressed or released (X11's numbers: 1 left, 2 middle, 3 right, 4 to 7 the wheel's notches, 8 and 9
    /// back and forward). <paramref name="smoothSource"/>: the wheel's notches come as smooth scrolling too, so its
    /// buttons are left out.
    /// </summary>
    private static void Button(X11Window window, uint button, bool down, bool smoothSource)
    {
        if (button is >= 4 and <= 7)
        {
            if (down && !smoothSource)
            {
                (float across, float downward) = button switch
                {
                    4 => (0f, -1f),
                    5 => (0f, 1f),
                    6 => (-1f, 0f),
                    _ => (1f, 0f),
                };
                SendWheel(window, across, downward);
            }

            return;
        }

        PointerButton which = button switch
        {
            1 => PointerButton.Left,
            2 => PointerButton.Middle,
            3 => PointerButton.Right,
            8 => PointerButton.Back,
            9 => PointerButton.Forward,
            _ => PointerButton.None,
        };
        if (which == PointerButton.None)
        {
            return;
        }

        if (which == PointerButton.Left)
        {
            LeftHeld = down;
        }

        (float x, float y) = window.ToWindow(s_pointerX, s_pointerY);
        if (down && which == PointerButton.Left && window.BeginResizeAt(x, y))
        {
            LeftHeld = false;
            return; // the frame's edge: the window manager resizes the window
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

    // Notches across and down (positive: right and down), scrolled by the window's step.
    private static void SendWheel(X11Window window, float notchesAcross, float notchesDown)
    {
        if (notchesAcross == 0 && notchesDown == 0)
        {
            return;
        }

        if (Tracing)
        {
            Trace($"wheel {notchesAcross} across, {notchesDown} down");
        }

        (float x, float y) = window.ToWindow(s_pointerX, s_pointerY);
        (float across, float down) = window.WheelSteps;
        PlatformEvent wheel = Event(PlatformEventKind.Wheel, window);
        wheel.X = x;
        wheel.Y = y;
        wheel.DeltaX = notchesAcross * across;
        wheel.DeltaY = notchesDown * down;
        Enqueue(wheel);
    }

    // The pointer: XInput 2 ------------------------------------------------------------------------------------

    // XI2's device events: event type at 8, device at 10, time at 12, detail at 16, root at 20, the window at 24,
    // then (after xcb's full sequence at 32) the point on the root at 36 and in the window at 44 (16.16 fixed), the
    // masks' lengths at 52 and 54, the source device at 56, flags at 60, the effective modifiers at 76 and the
    // button mask at 84, the valuator mask after it and the valuators' values (32.32 fixed) after that.
    private static void OnGeneric(byte* xEvent)
    {
        const int ExtensionField = 1, TypeField = 8, DeviceChangedType = 1;
        const int ButtonPressType = 4, ButtonReleaseType = 5, MotionType = 6;
        if (s_inputOpcode == 0 || xEvent[ExtensionField] != s_inputOpcode)
        {
            return;
        }

        int type = Xcb.U16(xEvent, TypeField);
        if (type == DeviceChangedType)
        {
            ReadScrollClasses();
            return;
        }

        const int TimeAt = 12, DetailAt = 16, EventAt = 24, RootXAt = 36, RootYAt = 40, EventXAt = 44;
        const int EventYAt = 48, SourceAt = 56, FlagsAt = 60, ModifiersAt = 76;
        LastTime = Xcb.U32(xEvent, TimeAt);
        s_modifiers = ModifiersOf(Xcb.U32(xEvent, ModifiersAt));
        if (ByHandle(Xcb.U32(xEvent, EventAt)) is not { } window)
        {
            return;
        }

        float x = Xcb.I32(xEvent, EventXAt) / 65536f, y = Xcb.I32(xEvent, EventYAt) / 65536f;
        ushort source = Xcb.U16(xEvent, SourceAt);
        switch (type)
        {
            case MotionType:
                (float across, float down) = Scrolled(xEvent, source);
                if (x != s_pointerX || y != s_pointerY || s_pointerFocus != window)
                {
                    PointerMoved(window, x, y);
                }

                SendWheel(window, across, down);
                break;
            case ButtonPressType:
            case ButtonReleaseType:
                const uint PointerEmulated = 1 << 16;
                (PressRootX, PressRootY) = (Xcb.I32(xEvent, RootXAt) >> 16, Xcb.I32(xEvent, RootYAt) >> 16);
                (s_pointerX, s_pointerY) = (x, y);
                bool emulated = (Xcb.U32(xEvent, FlagsAt) & PointerEmulated) != 0;
                uint button = Xcb.U32(xEvent, DetailAt);
                Button(window, button, type == ButtonPressType, emulated && SmoothDevices.Contains(source));
                break;
            default:
                break;
        }
    }

    // The scroll valuators a motion moved, as notches across and down since their last values.
    private static (float Across, float Down) Scrolled(byte* xEvent, ushort source)
    {
        const int ButtonsLengthAt = 52, ValuatorsLengthAt = 54, ButtonMaskAt = 84;
        int buttonsLength = Xcb.U16(xEvent, ButtonsLengthAt), valuatorsLength = Xcb.U16(xEvent, ValuatorsLengthAt);
        byte* mask = xEvent + ButtonMaskAt + (buttonsLength * 4);
        byte* values = mask + (valuatorsLength * 4);
        double across = 0, down = 0;
        int index = 0;
        for (int number = 0; number < valuatorsLength * 32; number++)
        {
            if ((mask[number / 8] & (1 << (number % 8))) == 0)
            {
                continue;
            }

            double value = Fixed3232(values + (index++ * 8));
            var key = (source, (ushort)number);
            if (!Scrolls.TryGetValue(key, out (bool Vertical, double Increment) scroll))
            {
                continue;
            }

            if (ScrollValues.TryGetValue(key, out double last))
            {
                double notches = (value - last) / scroll.Increment;
                if (scroll.Vertical)
                {
                    down += notches;
                }
                else
                {
                    across += notches;
                }
            }

            ScrollValues[key] = value;
        }

        return ((float)across, (float)down);
    }

    // Cursors ------------------------------------------------------------------------------------------------

    private static PointerCursor s_cursor, s_edgeCursor;
    private static readonly Dictionary<PointerCursor, uint> Cursors = [];
    private static nint s_cursorContext;
    private static uint s_cursorFont;

    /// <summary>The cursor over the app's windows.</summary>
    public static void SetCursor(PointerCursor cursor)
    {
        if (cursor != s_cursor)
        {
            s_cursor = cursor;
            ApplyCursor();
        }
    }

    /// <summary>The frame's edges show their own resize cursors while the pointer is over them.</summary>
    public static void SetEdgeCursor(PointerCursor cursor)
    {
        if (cursor != s_edgeCursor)
        {
            s_edgeCursor = cursor;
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
        uint id = CursorFor(cursor);
        const uint CursorAttribute = 0x4000;
        Xcb.xcb_change_window_attributes(Connection, window.Handle, CursorAttribute, &id);
        Xcb.xcb_flush(Connection);
    }

    // The theme's cursor of the shape's name (libxcb-cursor), else the core cursor font's glyph; made once each.
    private static uint CursorFor(PointerCursor cursor)
    {
        if (Cursors.TryGetValue(cursor, out uint made))
        {
            return made;
        }

        (string name, string legacy, ushort glyph) = CursorNames(cursor);
        uint id = LoadThemed(name);
        if (id == 0)
        {
            id = LoadThemed(legacy);
        }

        if (id == 0)
        {
            id = Glyph(glyph);
        }

        Cursors[cursor] = id;
        return id;
    }

    /// <summary>A cursor's name in themes (CSS's), its older X11 name, and its glyph in X11's cursor font.</summary>
    public static (string Name, string Legacy, ushort Glyph) CursorNames(PointerCursor cursor) => cursor switch
    {
        PointerCursor.Text => ("text", "xterm", 152),
        PointerCursor.Pointer => ("pointer", "hand2", 60),
        PointerCursor.Grab => ("grab", "openhand", 58),
        PointerCursor.Grabbing => ("grabbing", "closedhand", 52),
        PointerCursor.Move => ("move", "fleur", 52),
        PointerCursor.Crosshair => ("crosshair", "cross", 34),
        PointerCursor.NotAllowed => ("not-allowed", "crossed_circle", 0),
        PointerCursor.Wait => ("wait", "watch", 150),
        PointerCursor.Progress => ("progress", "left_ptr_watch", 150),
        PointerCursor.ResizeHorizontal => ("ew-resize", "sb_h_double_arrow", 108),
        PointerCursor.ResizeVertical => ("ns-resize", "sb_v_double_arrow", 116),
        PointerCursor.ResizeDiagonalDown => ("nwse-resize", "bottom_right_corner", 14),
        PointerCursor.ResizeDiagonalUp => ("nesw-resize", "bottom_left_corner", 12),
        _ => ("default", "left_ptr", 68),
    };

    private static uint LoadThemed(string name)
    {
        if (Xcb.CursorContextNew == null)
        {
            return 0;
        }

        if (s_cursorContext == 0)
        {
            nint context;
            if (Xcb.CursorContextNew(Connection, s_screen, &context) < 0)
            {
                return 0;
            }

            s_cursorContext = context;
        }

        byte[] text = [.. System.Text.Encoding.ASCII.GetBytes(name), 0];
        fixed (byte* pointer = text)
        {
            return Xcb.CursorLoad(s_cursorContext, pointer);
        }
    }

    private static uint Glyph(ushort glyph)
    {
        if (s_cursorFont == 0)
        {
            s_cursorFont = Xcb.xcb_generate_id(Connection);
            byte[] font = "cursor"u8.ToArray();
            fixed (byte* name = font)
            {
                Xcb.xcb_open_font(Connection, s_cursorFont, (ushort)font.Length, name);
            }
        }

        uint cursor = Xcb.xcb_generate_id(Connection);
        const ushort Full = 0xFFFF;
        Xcb.xcb_create_glyph_cursor(
            Connection, cursor, s_cursorFont, s_cursorFont, glyph, (ushort)(glyph + 1), 0, 0, 0, Full, Full, Full);
        return cursor;
    }
}
