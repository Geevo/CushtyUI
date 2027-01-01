using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Linux;

/// <summary>libxkbcommon: the keymap and the state of the keyboard, for Wayland's windows and X11's.</summary>
internal static unsafe partial class Xkb
{
    private const string Library = "libxkbcommon.so.0";

    /// <summary>The desktop's keymap as the window has it now (0: none yet), and a count of its changes.</summary>
    public static nint Keymap;
    public static int KeymapVersion;

    /// <summary>The modifiers and layout as of the last key, as the keymap numbers them.</summary>
    public static uint Depressed, Latched, Locked, Group;

    /// <summary>A new keymap from the desktop.</summary>
    public static void Use(nint keymap)
    {
        Keymap = keymap;
        Interlocked.Increment(ref KeymapVersion);
    }

    [LibraryImport(Library)]
    public static partial byte* xkb_keymap_get_as_string(nint keymap, int format);

    [LibraryImport(Library)]
    public static partial uint xkb_keymap_mod_get_index(nint keymap, byte* name);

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

    [LibraryImport(Library)]
    public static partial uint xkb_state_key_get_one_sym(nint state, uint key);

    [LibraryImport(Library)]
    public static partial void xkb_context_unref(nint context);

    [LibraryImport(Library)]
    public static partial void xkb_context_set_log_level(nint context, int level);

    [LibraryImport(Library)]
    public static partial nint xkb_compose_table_new_from_locale(nint context, byte* locale, int flags);

    [LibraryImport(Library)]
    public static partial void xkb_compose_table_unref(nint table);

    [LibraryImport(Library)]
    public static partial nint xkb_compose_state_new(nint table, int flags);

    [LibraryImport(Library)]
    public static partial void xkb_compose_state_reset(nint state);

    [LibraryImport(Library)]
    public static partial int xkb_compose_state_feed(nint state, uint keysym);

    [LibraryImport(Library)]
    public static partial int xkb_compose_state_get_status(nint state);

    [LibraryImport(Library)]
    public static partial int xkb_compose_state_get_utf8(nint state, byte* buffer, nuint size);
}
