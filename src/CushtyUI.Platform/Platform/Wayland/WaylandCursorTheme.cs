using System.Runtime.InteropServices;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.Wayland;

/// <summary>
/// The desktop's cursor theme (libwayland-cursor), for a compositor that can't be told a cursor's shape: still
/// pictures, shown on a surface of their own.
/// </summary>
internal sealed unsafe partial class WaylandCursorTheme
{
    private const string Library = "libwayland-cursor.so.0";

    [StructLayout(LayoutKind.Sequential)]
    private struct Cursor
    {
        public uint ImageCount;
        public Image** Images;
        public byte* Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Image
    {
        public uint Width, Height, HotspotX, HotspotY, Delay;
    }

    private readonly Dictionary<int, nint> _themes = []; // by size in pixels; 0 for one that can't be had
    private readonly string? _name = Environment.GetEnvironmentVariable("XCURSOR_THEME");
    private readonly int _size =
        int.TryParse(Environment.GetEnvironmentVariable("XCURSOR_SIZE"), out int size) && size is > 0 and <= 512
            ? size
            : 24;

    private nint _surface;
    private bool _missing;

    /// <summary>
    /// Shows the cursor over a window of this scale, or a plainer one the theme has; with neither, or without the
    /// library, the cursor stays as it is.
    /// </summary>
    public void Show(PointerCursor cursor, float scale, uint enterSerial)
    {
        if (_missing || WaylandConnection.Pointer == 0 || WaylandConnection.Shm == 0)
        {
            return;
        }

        try
        {
            Image* image = Pick(cursor, scale, out int bufferScale);
            nint buffer = image == null ? 0 : wl_cursor_image_get_buffer(image);
            if (buffer != 0)
            {
                Show(image, buffer, bufferScale, enterSerial);
            }
        }
        catch (TypeLoadException)
        {
            _missing = true; // no libwayland-cursor
        }
    }

    private void Show(Image* image, nint buffer, int scale, uint enterSerial)
    {
        if (_surface == 0)
        {
            _surface = Wl.Create(WaylandConnection.Compositor, 0, WaylandProtocols.Surface, [default]);
        }

        const uint SetCursor = 0, Attach = 1, Damage = 2, Commit = 6, SetBufferScale = 8;
        Wl.Request(
            WaylandConnection.Pointer, SetCursor,
            [
                WlArgument.Of(enterSerial), WlArgument.Of(_surface), WlArgument.Of((int)image->HotspotX / scale),
                WlArgument.Of((int)image->HotspotY / scale),
            ]);
        if (Wl.wl_proxy_get_version(_surface) >= 3)
        {
            Wl.Request(_surface, SetBufferScale, [WlArgument.Of(scale)]);
        }

        Wl.Request(_surface, Attach, [WlArgument.Of(buffer), default, default]);
        Wl.Request(
            _surface, Damage,
            [default, default, WlArgument.Of(image->Width), WlArgument.Of(image->Height)]);
        Wl.Request(_surface, Commit);
    }

    // The sharpest picture that shows at the cursor's own size. A theme gives its nearest size when it lacks the one
    // asked for, and a compositor ends the app for a buffer its scale doesn't divide.
    private Image* Pick(PointerCursor cursor, float windowScale, out int scale)
    {
        Image* plain = Find(cursor, _size);
        bool scales = Wl.wl_proxy_get_version(WaylandConnection.Compositor) >= 3;
        for (scale = scales ? (int)MathF.Ceiling(windowScale) : 1; plain != null && scale > 1; scale--)
        {
            Image* larger = Find(cursor, _size * scale);
            if (larger != null && larger->Width % scale == 0 && larger->Height % scale == 0
                && larger->Width > plain->Width * (scale - 0.5f))
            {
                return larger;
            }
        }

        scale = 1;
        return plain;
    }

    private Image* Find(PointerCursor cursor, int size)
    {
        if (!_themes.TryGetValue(size, out nint theme))
        {
            fixed (byte* name = _name is { Length: > 0 } ? Wl.Utf8(_name) : null)
            {
                theme = wl_cursor_theme_load(name, size, WaylandConnection.Shm);
            }

            _themes[size] = theme;
        }

        if (theme == 0)
        {
            return null;
        }

        (string shape, string legacy, _) = LinuxCursors.Names(cursor);
        (string plain, string plainLegacy, _) = LinuxCursors.Names(PointerCursor.Default);
        foreach (string candidate in (ReadOnlySpan<string>)[shape, legacy, plain, plainLegacy])
        {
            fixed (byte* name = Wl.Utf8(candidate))
            {
                Cursor* found = wl_cursor_theme_get_cursor(theme, name);
                if (found != null && found->ImageCount > 0)
                {
                    return found->Images[0];
                }
            }
        }

        return null;
    }

    [LibraryImport(Library)]
    private static partial nint wl_cursor_theme_load(byte* name, int size, nint shm);

    [LibraryImport(Library)]
    private static partial Cursor* wl_cursor_theme_get_cursor(nint theme, byte* name);

    [LibraryImport(Library)]
    private static partial nint wl_cursor_image_get_buffer(Image* image);
}
