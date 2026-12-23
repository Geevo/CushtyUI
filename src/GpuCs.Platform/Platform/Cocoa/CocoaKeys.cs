namespace GpuCs.Platform.Cocoa;

/// <summary>
/// A Mac's keys as gpu-cs's <see cref="Keys"/>: the keys that type nothing by their virtual key code (kVK_...), the
/// rest as the character they type on the layout in use with no modifier held, a letter in lower case.
/// </summary>
internal static class CocoaKeys
{
    private const int Mask = 1 << 30;

    // The modifier keys as SDL's scancodes number them, which Keys.IsModifier reads.
    private const int LeftCtrl = Mask | 224, LeftShift = Mask | 225, LeftAlt = Mask | 226, LeftMeta = Mask | 227;
    private const int RightCtrl = Mask | 228, RightShift = Mask | 229, RightAlt = Mask | 230, RightMeta = Mask | 231;

    /// <summary>The key for a key code that types nothing (Return, the arrows, F5, a modifier), or 0.</summary>
    public static int Named(ushort keyCode) => keyCode switch
    {
        0x24 => Keys.Enter,
        0x30 => Keys.Tab,
        0x31 => Keys.Space,
        0x33 => Keys.Backspace, // kVK_Delete: the key above Return
        0x35 => Keys.Escape,
        0x75 => Keys.Delete, // kVK_ForwardDelete
        0x4C => Keys.KeypadEnter,
        0x72 => Keys.Insert, // kVK_Help, where a PC keyboard has Insert
        0x73 => Keys.Home,
        0x77 => Keys.End,
        0x74 => Keys.PageUp,
        0x79 => Keys.PageDown,
        0x7B => Keys.Left,
        0x7C => Keys.Right,
        0x7D => Keys.Down,
        0x7E => Keys.Up,
        0x7A => Keys.F1,
        0x78 => Keys.F2,
        0x63 => Keys.F3,
        0x76 => Keys.F4,
        0x60 => Keys.F5,
        0x61 => Keys.F6,
        0x62 => Keys.F7,
        0x64 => Keys.F8,
        0x65 => Keys.F9,
        0x6D => Keys.F10,
        0x67 => Keys.F11,
        0x6F => Keys.F12,
        0x6E => Keys.Application, // kVK_ContextualMenu
        0x37 => LeftCtrl, // Command, the Mac's Ctrl: what a shortcut is held with
        0x36 => RightCtrl,
        0x38 => LeftShift,
        0x3C => RightShift,
        0x3A => LeftAlt, // Option
        0x3D => RightAlt,
        0x3B => LeftMeta, // Control
        0x3E => RightMeta,
        _ => 0,
    };

    /// <summary>
    /// The key a US layout has at a key code that types a character: what a key comes as where the layout in use
    /// says nothing for it.
    /// </summary>
    public static int UnitedStatesLayout(ushort keyCode) => keyCode switch
    {
        0x00 => 'a',
        0x01 => 's',
        0x02 => 'd',
        0x03 => 'f',
        0x04 => 'h',
        0x05 => 'g',
        0x06 => 'z',
        0x07 => 'x',
        0x08 => 'c',
        0x09 => 'v',
        0x0B => 'b',
        0x0C => 'q',
        0x0D => 'w',
        0x0E => 'e',
        0x0F => 'r',
        0x10 => 'y',
        0x11 => 't',
        0x12 => '1',
        0x13 => '2',
        0x14 => '3',
        0x15 => '4',
        0x16 => '6',
        0x17 => '5',
        0x18 => '=',
        0x19 => '9',
        0x1A => '7',
        0x1B => '-',
        0x1C => '8',
        0x1D => '0',
        0x1E => ']',
        0x1F => 'o',
        0x20 => 'u',
        0x21 => '[',
        0x22 => 'i',
        0x23 => 'p',
        0x25 => 'l',
        0x26 => 'j',
        0x27 => '\'',
        0x28 => 'k',
        0x29 => ';',
        0x2A => '\\',
        0x2B => ',',
        0x2C => '/',
        0x2D => 'n',
        0x2E => 'm',
        0x2F => '.',
        0x32 => '`',
        _ => 0,
    };

    /// <summary>
    /// The key for a key code and the character it types on the layout in use with no modifier held (0 for none): a
    /// named key, else that character in lower case, else the US layout's.
    /// </summary>
    public static int Key(ushort keyCode, char unmodified)
    {
        int named = Named(keyCode);
        if (named != 0)
        {
            return named;
        }

        if (unmodified > ' ' && unmodified != 0x7F && !char.IsSurrogate(unmodified) && unmodified < 0xF700)
        {
            return char.ToLowerInvariant(unmodified);
        }

        return UnitedStatesLayout(keyCode);
    }

    /// <summary>
    /// NSEventModifierFlags as gpu-cs's: ⌘ is Ctrl, the key shortcuts are held with and a click adds to a selection
    /// with, as Ctrl is elsewhere; ⌃ is Meta, ⌥ Alt and ⇧ Shift. Shortcuts show them with the Mac's own signs.
    /// </summary>
    public static KeyModifiers Modifiers(ulong flags)
    {
        const ulong Shift = 1 << 17, Control = 1 << 18, Option = 1 << 19, Command = 1 << 20;
        KeyModifiers modifiers = KeyModifiers.None;
        if ((flags & Shift) != 0)
        {
            modifiers |= KeyModifiers.Shift;
        }

        if ((flags & Command) != 0)
        {
            modifiers |= KeyModifiers.Ctrl;
        }

        if ((flags & Option) != 0)
        {
            modifiers |= KeyModifiers.Alt;
        }

        if ((flags & Control) != 0)
        {
            modifiers |= KeyModifiers.Meta;
        }

        return modifiers;
    }

    /// <summary>Whether a modifier key's own flag is set: it went down, where clear it came up.</summary>
    public static bool ModifierDown(ushort keyCode, ulong flags)
    {
        // The device-dependent bits AppKit keeps for each side's key, then the shared one for the side unknown.
        ulong own = keyCode switch
        {
            0x3B => 0x1,       // NX_DEVICELCTLKEYMASK
            0x3E => 0x2000,    // NX_DEVICERCTLKEYMASK
            0x38 => 0x2,       // NX_DEVICELSHIFTKEYMASK
            0x3C => 0x4,       // NX_DEVICERSHIFTKEYMASK
            0x37 => 0x8,       // NX_DEVICELCMDKEYMASK
            0x36 => 0x10,      // NX_DEVICERCMDKEYMASK
            0x3A => 0x20,      // NX_DEVICELALTKEYMASK
            0x3D => 0x40,      // NX_DEVICERALTKEYMASK
            _ => 0,
        };
        return own != 0 && (flags & own) != 0;
    }
}
