namespace CushtyUI.Platform.Win32;

/// <summary>
/// Windows' virtual keys as the key codes the framework uses (<see cref="Keys"/>): a printable key is the character it
/// types unshifted on the layout in use, letters lower case; any other is its USB usage (the SDL scancode) with bit 30
/// set, as SDL gives them, so the same shortcuts match on either window system.
/// </summary>
internal static class Win32Keys
{
    private const int Mask = 1 << 30;

    // Virtual keys (winuser.h), named in words.
    private const int Back = 0x08, Tab = 0x09, Return = 0x0D, Shift = 0x10, Control = 0x11, Alt = 0x12;
    private const int Pause = 0x13, CapsLock = 0x14, Escape = 0x1B, Space = 0x20, PageUp = 0x21, PageDown = 0x22;
    private const int End = 0x23, Home = 0x24, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28;
    private const int PrintScreen = 0x2C, Insert = 0x2D, Delete = 0x2E, LeftWindows = 0x5B, RightWindows = 0x5C;
    private const int Applications = 0x5D, Numpad0 = 0x60, Numpad9 = 0x69, Multiply = 0x6A, Add = 0x6B;
    private const int Subtract = 0x6D, Decimal = 0x6E, Divide = 0x6F, F1 = 0x70, F12 = 0x7B, F13 = 0x7C, F24 = 0x87;
    private const int NumLock = 0x90, ScrollLock = 0x91, LeftShift = 0xA0, RightShift = 0xA1;
    private const int BrowserBack = 0xA6, BrowserForward = 0xA7, Process = 0xE5;
    private const uint VirtualKeyToChar = 2; // MAPVK_VK_TO_CHAR
    private const uint ScancodeToVirtualKeyEx = 3; // MAPVK_VSC_TO_VK_EX

    /// <summary>
    /// The key code of a <c>WM_KEYDOWN</c> or <c>WM_KEYUP</c>, from its virtual key and lParam (scancode and extended
    /// bit); 0 for a key the app has no code for, or one the IME is taking.
    /// </summary>
    public static int FromVirtualKey(int virtualKey, nint lParam)
    {
        bool extended = (lParam & (1 << 24)) != 0;
        uint scancode = (uint)((lParam >> 16) & 0xFF);
        return virtualKey switch
        {
            Back => Keys.Backspace,
            Tab => Keys.Tab,
            Return => extended ? Keys.KeypadEnter : Keys.Enter,
            Escape => Keys.Escape,
            Space => Keys.Space,
            Delete => Keys.Delete,
            PageUp => Keys.PageUp,
            PageDown => Keys.PageDown,
            End => Keys.End,
            Home => Keys.Home,
            Left => Keys.Left,
            Up => Keys.Up,
            Right => Keys.Right,
            Down => Keys.Down,
            Insert => Keys.Insert,
            >= '0' and <= '9' => virtualKey,
            >= 'A' and <= 'Z' => virtualKey + 32,
            Shift => Win32.MapVirtualKeyW(scancode, ScancodeToVirtualKeyEx) == RightShift
                ? Keys.RightShift
                : Keys.LeftShift,
            LeftShift => Keys.LeftShift,
            RightShift => Keys.RightShift,
            Control => extended ? Keys.RightCtrl : Keys.LeftCtrl,
            Alt => extended ? Keys.RightAlt : Keys.LeftAlt,
            LeftWindows => Keys.LeftMeta,
            RightWindows => Keys.RightMeta,
            Applications => Keys.Application,
            Numpad0 => Mask | 98,
            > Numpad0 and <= Numpad9 => Mask | (89 + virtualKey - Numpad0 - 1),
            Multiply => Mask | 85,
            Add => Mask | 87,
            Subtract => Mask | 86,
            Decimal => Mask | 99,
            Divide => Mask | 84,
            >= F1 and <= F12 => Mask | (58 + virtualKey - F1),
            >= F13 and <= F24 => Mask | (104 + virtualKey - F13),
            NumLock => Mask | 83,
            ScrollLock => Mask | 71,
            CapsLock => Mask | 57,
            PrintScreen => Mask | 70,
            Pause => Mask | 72,
            BrowserBack => Keys.BrowserBack,
            BrowserForward => Keys.BrowserForward,
            Process => 0,
            _ => Punctuation(virtualKey),
        };
    }

    // An OEM key (comma, brackets, the quote and the rest): the character it types unshifted on this layout.
    private static int Punctuation(int virtualKey)
    {
        uint character = Win32.MapVirtualKeyW((uint)virtualKey, VirtualKeyToChar) & 0x7FFF; // bit 31: a dead key
        if (character is 0 or < 0x20)
        {
            return 0;
        }

        return char.ToLowerInvariant((char)character);
    }

    /// <summary>The virtual key of a key code, for the bench's posted keys: letters, digits and the arrows.</summary>
    public static int ToVirtualKey(int key) => key switch
    {
        Keys.Left => Left,
        Keys.Right => Right,
        Keys.Up => Up,
        Keys.Down => Down,
        Keys.PageUp => PageUp,
        Keys.PageDown => PageDown,
        Keys.Home => Home,
        Keys.End => End,
        Keys.Enter => Return,
        >= 'a' and <= 'z' => key - 32,
        _ => key,
    };

    /// <summary>The modifiers held now.</summary>
    public static KeyModifiers Modifiers()
    {
        KeyModifiers modifiers = KeyModifiers.None;
        if (Win32.GetKeyState(Shift) < 0)
        {
            modifiers |= KeyModifiers.Shift;
        }

        if (Win32.GetKeyState(Control) < 0)
        {
            modifiers |= KeyModifiers.Ctrl;
        }

        if (Win32.GetKeyState(Alt) < 0)
        {
            modifiers |= KeyModifiers.Alt;
        }

        if (Win32.GetKeyState(LeftWindows) < 0 || Win32.GetKeyState(RightWindows) < 0)
        {
            modifiers |= KeyModifiers.Meta;
        }

        return modifiers;
    }
}
