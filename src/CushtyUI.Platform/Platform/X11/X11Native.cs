using System.Runtime.InteropServices;

namespace CushtyUI.Platform.X11;

/// <summary>
/// libxcb and libxkbcommon-x11, which every X11 desktop has, and the extensions' libraries CushtyUI uses where they are
/// there (XInput 2 for smooth scrolling, the cursor theme, input shapes, RandR): those are looked up as the
/// connection opens, each a null function where its library is missing.
/// </summary>
internal static unsafe partial class Xcb
{
    public const string Library = "libxcb.so.1";
    public const string XkbX11 = "libxkbcommon-x11.so.0";
    public const string XcbXkb = "libxcb-xkb.so.1";

    [LibraryImport(Library)]
    public static partial nint xcb_connect(byte* displayName, int* screen);

    [LibraryImport(Library)]
    public static partial int xcb_connection_has_error(nint connection);

    [LibraryImport(Library)]
    public static partial void xcb_disconnect(nint connection);

    [LibraryImport(Library)]
    public static partial int xcb_get_file_descriptor(nint connection);

    [LibraryImport(Library)]
    public static partial nint xcb_get_setup(nint connection);

    [LibraryImport(Library)]
    public static partial ScreenIterator xcb_setup_roots_iterator(nint setup);

    [LibraryImport(Library)]
    public static partial uint xcb_get_maximum_request_length(nint connection);

    [LibraryImport(Library)]
    public static partial uint xcb_generate_id(nint connection);

    [LibraryImport(Library)]
    public static partial int xcb_flush(nint connection);

    [LibraryImport(Library)]
    public static partial byte* xcb_poll_for_event(nint connection);

    [LibraryImport(Library)]
    public static partial byte* xcb_poll_for_queued_event(nint connection);

    [LibraryImport(Library)]
    public static partial uint xcb_create_window(
        nint connection, byte depth, uint window, uint parent, short x, short y, ushort width, ushort height,
        ushort borderWidth, ushort windowClass, uint visual, uint valueMask, uint* values);

    [LibraryImport(Library)]
    public static partial uint xcb_create_colormap(
        nint connection, byte alloc, uint colormap, uint window, uint visual);

    [LibraryImport(Library)]
    public static partial uint xcb_free_colormap(nint connection, uint colormap);

    [LibraryImport(Library)]
    public static partial uint xcb_map_window(nint connection, uint window);

    [LibraryImport(Library)]
    public static partial uint xcb_destroy_window(nint connection, uint window);

    [LibraryImport(Library)]
    public static partial uint xcb_change_window_attributes(nint connection, uint window, uint valueMask, uint* values);

    [LibraryImport(Library)]
    public static partial uint xcb_configure_window(nint connection, uint window, ushort valueMask, uint* values);

    [LibraryImport(Library)]
    public static partial uint xcb_change_property(
        nint connection, byte mode, uint window, uint property, uint type, byte format, uint length, void* data);

    [LibraryImport(Library)]
    public static partial uint xcb_delete_property(nint connection, uint window, uint property);

    [LibraryImport(Library)]
    public static partial uint xcb_get_property(
        nint connection, byte delete, uint window, uint property, uint type, uint offset, uint length);

    [LibraryImport(Library)]
    public static partial byte* xcb_get_property_reply(nint connection, uint cookie, nint* error);

    [LibraryImport(Library)]
    public static partial byte* xcb_get_property_value(byte* reply);

    [LibraryImport(Library)]
    public static partial int xcb_get_property_value_length(byte* reply);

    [LibraryImport(Library)]
    public static partial uint xcb_intern_atom(nint connection, byte onlyIfExists, ushort length, byte* name);

    [LibraryImport(Library)]
    public static partial byte* xcb_intern_atom_reply(nint connection, uint cookie, nint* error);

    [LibraryImport(Library)]
    public static partial uint xcb_send_event(
        nint connection, byte propagate, uint destination, uint eventMask, byte* message);

    [LibraryImport(Library)]
    public static partial uint xcb_get_selection_owner(nint connection, uint selection);

    [LibraryImport(Library)]
    public static partial byte* xcb_get_selection_owner_reply(nint connection, uint cookie, nint* error);

    [LibraryImport(Library)]
    public static partial uint xcb_set_selection_owner(nint connection, uint owner, uint selection, uint time);

    [LibraryImport(Library)]
    public static partial uint xcb_convert_selection(
        nint connection, uint requestor, uint selection, uint target, uint property, uint time);

    [LibraryImport(Library)]
    public static partial uint xcb_ungrab_pointer(nint connection, uint time);

    [LibraryImport(Library)]
    public static partial uint xcb_query_pointer(nint connection, uint window);

    [LibraryImport(Library)]
    public static partial byte* xcb_query_pointer_reply(nint connection, uint cookie, nint* error);

    [LibraryImport(Library)]
    public static partial uint xcb_translate_coordinates(nint connection, uint source, uint target, short x, short y);

    [LibraryImport(Library)]
    public static partial byte* xcb_translate_coordinates_reply(nint connection, uint cookie, nint* error);

    [LibraryImport(Library)]
    public static partial uint xcb_open_font(nint connection, uint font, ushort length, byte* name);

    [LibraryImport(Library)]
    public static partial uint xcb_create_glyph_cursor(
        nint connection, uint cursor, uint sourceFont, uint maskFont, ushort sourceChar, ushort maskChar,
        ushort foreRed, ushort foreGreen, ushort foreBlue, ushort backRed, ushort backGreen, ushort backBlue);

    [LibraryImport(Library)]
    public static partial byte* xcb_get_extension_data(nint connection, nint extension);

    [LibraryImport(Library)]
    public static partial byte* xcb_wait_for_reply(nint connection, uint request, nint* error);

    [LibraryImport(XkbX11)]
    public static partial int xkb_x11_setup_xkb_extension(
        nint connection, ushort major, ushort minor, int flags, ushort* majorOut, ushort* minorOut, byte* baseEvent,
        byte* baseError);

    [LibraryImport(XkbX11)]
    public static partial int xkb_x11_get_core_keyboard_device_id(nint connection);

    [LibraryImport(XcbXkb)]
    public static partial uint xcb_xkb_select_events(
        nint connection, ushort device, ushort affectWhich, ushort clear, ushort selectAll, ushort affectMap,
        ushort map, void* details);

    [LibraryImport(XkbX11)]
    public static partial nint xkb_x11_keymap_new_from_device(nint context, nint connection, int device, int flags);

    [LibraryImport(XkbX11)]
    public static partial nint xkb_x11_state_new_from_device(nint keymap, nint connection, int device);

    // Optional libraries: a function is null where its library is missing --------------------------------------

    /// <summary>XInput 2: libxcb-xinput's extension id, query_version, query_device and select_events.</summary>
    public static nint InputExtension;
    public static delegate* unmanaged<nint, ushort, ushort, uint> InputQueryVersion;
    public static delegate* unmanaged<nint, uint, nint*, byte*> InputQueryVersionReply;
    public static delegate* unmanaged<nint, ushort, uint> InputQueryDevice;
    public static delegate* unmanaged<nint, uint, nint*, byte*> InputQueryDeviceReply;
    public static delegate* unmanaged<nint, uint, ushort, void*, uint> InputSelectEvents;

    /// <summary>libxcb-cursor: the cursor theme's cursors by name.</summary>
    public static delegate* unmanaged<nint, nint, nint*, int> CursorContextNew;
    public static delegate* unmanaged<nint, byte*, uint> CursorLoad;

    /// <summary>libxcb-shape: the window's input region.</summary>
    public static delegate* unmanaged<nint, byte, byte, byte, uint, short, short, uint, Rectangle*, uint>
        ShapeRectangles;

    /// <summary>libxcb-randr: the screens, their names and refresh rates.</summary>
    public static delegate* unmanaged<nint, uint, uint> RandrResources;
    public static delegate* unmanaged<nint, uint, nint*, byte*> RandrResourcesReply;
    public static delegate* unmanaged<nint, uint, uint, uint> RandrCrtcInfo;
    public static delegate* unmanaged<nint, uint, nint*, byte*> RandrCrtcInfoReply;
    public static delegate* unmanaged<nint, uint, uint, uint> RandrOutputInfo;
    public static delegate* unmanaged<nint, uint, nint*, byte*> RandrOutputInfoReply;

    /// <summary>Looks up the optional libraries' functions, each library once.</summary>
    public static void LoadOptional()
    {
        if (NativeLibrary.TryLoad("libxcb-xinput.so.0", out nint input))
        {
            InputExtension = Export(input, "xcb_input_id");
            InputQueryVersion = (delegate* unmanaged<nint, ushort, ushort, uint>)
                Export(input, "xcb_input_xi_query_version");
            InputQueryVersionReply = (delegate* unmanaged<nint, uint, nint*, byte*>)
                Export(input, "xcb_input_xi_query_version_reply");
            InputQueryDevice = (delegate* unmanaged<nint, ushort, uint>)Export(input, "xcb_input_xi_query_device");
            InputQueryDeviceReply = (delegate* unmanaged<nint, uint, nint*, byte*>)
                Export(input, "xcb_input_xi_query_device_reply");
            InputSelectEvents = (delegate* unmanaged<nint, uint, ushort, void*, uint>)
                Export(input, "xcb_input_xi_select_events");
        }

        if (NativeLibrary.TryLoad("libxcb-cursor.so.0", out nint cursor))
        {
            CursorContextNew = (delegate* unmanaged<nint, nint, nint*, int>)Export(cursor, "xcb_cursor_context_new");
            CursorLoad = (delegate* unmanaged<nint, byte*, uint>)Export(cursor, "xcb_cursor_load_cursor");
        }

        if (NativeLibrary.TryLoad("libxcb-shape.so.0", out nint shape))
        {
            ShapeRectangles = (delegate* unmanaged<nint, byte, byte, byte, uint, short, short, uint, Rectangle*, uint>)
                Export(shape, "xcb_shape_rectangles");
        }

        if (NativeLibrary.TryLoad("libxcb-randr.so.0", out nint randr))
        {
            RandrResources = (delegate* unmanaged<nint, uint, uint>)
                Export(randr, "xcb_randr_get_screen_resources_current");
            RandrResourcesReply = (delegate* unmanaged<nint, uint, nint*, byte*>)
                Export(randr, "xcb_randr_get_screen_resources_current_reply");
            RandrCrtcInfo = (delegate* unmanaged<nint, uint, uint, uint>)Export(randr, "xcb_randr_get_crtc_info");
            RandrCrtcInfoReply = (delegate* unmanaged<nint, uint, nint*, byte*>)
                Export(randr, "xcb_randr_get_crtc_info_reply");
            RandrOutputInfo = (delegate* unmanaged<nint, uint, uint, uint>)Export(randr, "xcb_randr_get_output_info");
            RandrOutputInfoReply = (delegate* unmanaged<nint, uint, nint*, byte*>)
                Export(randr, "xcb_randr_get_output_info_reply");
        }
    }

    private static nint Export(nint library, string name) =>
        NativeLibrary.TryGetExport(library, name, out nint address) ? address : 0;

    /// <summary>A reply's or event's field: little-endian, as X11 clients on x64 and arm64 get them.</summary>
    public static ushort U16(byte* data, int offset) => *(ushort*)(data + offset);

    public static short I16(byte* data, int offset) => *(short*)(data + offset);

    public static uint U32(byte* data, int offset) => *(uint*)(data + offset);

    public static int I32(byte* data, int offset) => *(int*)(data + offset);
}

/// <summary>xcb_screen_iterator_t: the screen, how many are left after it, and its index.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ScreenIterator
{
    public byte* Data;
    public int Remaining;
    public int Index;
}

/// <summary>xcb_rectangle_t.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct Rectangle
{
    public short X, Y;
    public ushort Width, Height;
}
