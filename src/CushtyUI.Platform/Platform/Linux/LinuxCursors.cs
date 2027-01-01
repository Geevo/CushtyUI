namespace CushtyUI.Platform.Linux;

/// <summary>What the cursors are called in Linux's cursor themes, for Wayland's windows and X11's.</summary>
internal static class LinuxCursors
{
    /// <summary>A cursor's name in themes (CSS's), its older X11 name, and its glyph in X11's cursor font.</summary>
    public static (string Name, string Legacy, ushort Glyph) Names(PointerCursor cursor) => cursor switch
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
}
