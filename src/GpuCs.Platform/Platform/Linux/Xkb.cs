using System.Runtime.InteropServices;

namespace GpuCs.Platform.Linux;

/// <summary>libxkbcommon: the keymap and the state of the keyboard, for Wayland's windows and X11's.</summary>
internal static unsafe partial class Xkb
{
    private const string Library = "libxkbcommon.so.0";

    [LibraryImport(Library)]
    public static partial nint xkb_context_new(int flags);

    [LibraryImport(Library)]
    public static partial nint xkb_keymap_new_from_string(nint context, byte* text, int format, int flags);

    [LibraryImport(Library)]
    public static partial void xkb_keymap_unref(nint keymap);

    [LibraryImport(Library)]
    public static partial int xkb_keymap_key_repeats(nint keymap, uint key);

    [LibraryImport(Library)]
    public static partial int xkb_keymap_key_get_syms_by_level(
        nint keymap, uint key, uint layout, uint level, uint** syms);

    [LibraryImport(Library)]
    public static partial nint xkb_state_new(nint keymap);

    [LibraryImport(Library)]
    public static partial void xkb_state_unref(nint state);

    [LibraryImport(Library)]
    public static partial int xkb_state_update_mask(
        nint state, uint depressed, uint latched, uint locked, uint depressedLayout, uint latchedLayout,
        uint lockedLayout);

    [LibraryImport(Library)]
    public static partial int xkb_state_key_get_utf8(nint state, uint key, byte* buffer, nuint size);

    [LibraryImport(Library)]
    public static partial uint xkb_state_key_get_layout(nint state, uint key);

    [LibraryImport(Library)]
    public static partial int xkb_state_mod_name_is_active(nint state, byte* name, int type);

    [LibraryImport(Library)]
    public static partial uint xkb_keysym_to_utf32(uint keysym);
}
