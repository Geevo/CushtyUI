namespace GpuCs.Platform.Linux;

/// <summary>
/// Linux's key codes (evdev, as <c>wl_keyboard.key</c> gives them, and X11's keycodes less 8) as the app's keys,
/// which are SDL's keycodes: a key that types a character is that character unshifted on the layout (read from the
/// keymap), any other its USB usage with bit 30 set.
/// </summary>
internal static class LinuxKeys
{
    private const int Mask = 1 << 30;

    /// <summary>The key's keycode where it isn't the character it types; 0 to read that from the keymap.</summary>
    public static int Fixed(uint evdev) => evdev switch
    {
        1 => 0x1B, // Escape
        14 => 0x08, // Backspace
        15 => 0x09, // Tab
        28 => 0x0D, // Enter
        111 => 0x7F, // Delete
        29 => Mask | 224, // left Ctrl
        42 => Mask | 225, // left Shift
        56 => Mask | 226, // left Alt
        125 => Mask | 227, // left Meta
        97 => Mask | 228, // right Ctrl
        54 => Mask | 229, // right Shift
        100 => Mask | 230, // right Alt
        126 => Mask | 231, // right Meta
        58 => Mask | 57, // Caps Lock
        >= 59 and <= 68 => Mask | (int)(58 + evdev - 59), // F1 to F10
        87 => Mask | 68, // F11
        88 => Mask | 69, // F12
        >= 183 and <= 194 => Mask | (int)(104 + evdev - 183), // F13 to F24
        99 => Mask | 70, // Print Screen
        70 => Mask | 71, // Scroll Lock
        119 => Mask | 72, // Pause
        110 => Mask | 73, // Insert
        102 => Mask | 74, // Home
        104 => Mask | 75, // Page Up
        107 => Mask | 77, // End
        109 => Mask | 78, // Page Down
        106 => Mask | 79, // Right
        105 => Mask | 80, // Left
        108 => Mask | 81, // Down
        103 => Mask | 82, // Up
        69 => Mask | 83, // Num Lock
        98 => Mask | 84, // keypad /
        55 => Mask | 85, // keypad *
        74 => Mask | 86, // keypad -
        78 => Mask | 87, // keypad +
        96 => Mask | 88, // keypad Enter
        79 => Mask | 89, // keypad 1
        80 => Mask | 90,
        81 => Mask | 91,
        75 => Mask | 92,
        76 => Mask | 93,
        77 => Mask | 94,
        71 => Mask | 95,
        72 => Mask | 96,
        73 => Mask | 97, // keypad 9
        82 => Mask | 98, // keypad 0
        83 => Mask | 99, // keypad .
        127 => Mask | 101, // Menu
        158 => Mask | 282, // browser Back
        159 => Mask | 283, // browser Forward
        _ => 0,
    };

    /// <summary>A character's keycode: the character, lowercased as SDL gives letters.</summary>
    public static int FromCharacter(uint codepoint)
    {
        if (codepoint < 0x20 || codepoint == 0x7F)
        {
            return 0;
        }

        if (codepoint < 0x10000 && char.IsUpper((char)codepoint))
        {
            return char.ToLowerInvariant((char)codepoint);
        }

        return (int)codepoint;
    }
}
