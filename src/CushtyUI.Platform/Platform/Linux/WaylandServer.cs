using System.Runtime.InteropServices;
using CushtyUI.Platform.Wayland;

namespace CushtyUI.Platform.Linux;

/// <summary>
/// libwayland-server, loaded by name: the side of the protocol a compositor speaks, for the one the web views draw
/// into (<see cref="WebCompositor"/>). It reads and writes the wire, passes descriptors and keeps the objects; what
/// each request means is the compositor's.
/// </summary>
internal static unsafe partial class WaylandServer
{
    public const string Library = "libwayland-server.so.0";
    public const uint Readable = 1; // WL_EVENT_READABLE

    [LibraryImport(Library)]
    public static partial nint wl_display_create();

    [LibraryImport(Library)]
    public static partial void wl_display_destroy(nint display);

    [LibraryImport(Library)]
    public static partial nint wl_display_get_event_loop(nint display);

    [LibraryImport(Library)]
    public static partial void wl_display_flush_clients(nint display);

    [LibraryImport(Library)]
    public static partial int wl_display_init_shm(nint display);

    [LibraryImport(Library)]
    public static partial uint wl_display_next_serial(nint display);

    [LibraryImport(Library)]
    public static partial int wl_event_loop_dispatch(nint loop, int timeout);

    [LibraryImport(Library)]
    public static partial nint wl_event_loop_add_fd(
        nint loop, int fd, uint mask, delegate* unmanaged<int, uint, nint, int> handler, nint data);

    [LibraryImport(Library)]
    public static partial nint wl_client_create(nint display, int fd);

    [LibraryImport(Library)]
    public static partial byte* wl_display_add_socket_auto(nint display);

    [LibraryImport(Library)]
    public static partial void wl_client_destroy(nint client);

    [LibraryImport(Library)]
    public static partial nint wl_global_create(
        nint display, WlInterface* wlInterface, int version, nint data,
        delegate* unmanaged<nint, nint, uint, uint, void> bind);

    [LibraryImport(Library)]
    public static partial nint wl_resource_create(nint client, WlInterface* wlInterface, int version, uint id);

    [LibraryImport(Library)]
    public static partial void wl_resource_set_dispatcher(
        nint resource, delegate* unmanaged<nint, nint, uint, WlMessage*, WlArgument*, int> dispatcher,
        nint implementation, nint data, delegate* unmanaged<nint, void> destroy);

    [LibraryImport(Library)]
    public static partial void wl_resource_post_event_array(nint resource, uint opcode, WlArgument* args);

    [LibraryImport(Library)]
    public static partial void wl_resource_destroy(nint resource);

    [LibraryImport(Library)]
    public static partial nint wl_resource_get_user_data(nint resource);

    [LibraryImport(Library)]
    public static partial int wl_resource_get_version(nint resource);

    [LibraryImport(Library)]
    public static partial nint wl_resource_get_client(nint resource);

    [LibraryImport(Library)]
    public static partial nint wl_shm_buffer_get(nint resource);

    [LibraryImport(Library)]
    public static partial void* wl_shm_buffer_get_data(nint buffer);

    [LibraryImport(Library)]
    public static partial int wl_shm_buffer_get_stride(nint buffer);

    [LibraryImport(Library)]
    public static partial uint wl_shm_buffer_get_format(nint buffer);

    [LibraryImport(Library)]
    public static partial int wl_shm_buffer_get_width(nint buffer);

    [LibraryImport(Library)]
    public static partial int wl_shm_buffer_get_height(nint buffer);

    [LibraryImport(Library)]
    public static partial void wl_shm_buffer_begin_access(nint buffer);

    [LibraryImport(Library)]
    public static partial void wl_shm_buffer_end_access(nint buffer);

    /// <summary>An event with these arguments.</summary>
    public static void Post(nint resource, uint opcode, ReadOnlySpan<WlArgument> args = default)
    {
        fixed (WlArgument* pointer = args)
        {
            wl_resource_post_event_array(resource, opcode, pointer);
        }
    }

    /// <summary>An event whose one argument is text.</summary>
    public static void PostText(nint resource, uint opcode, string text)
    {
        fixed (byte* utf8 = Wl.Utf8(text))
        {
            Post(resource, opcode, [WlArgument.Of((nint)utf8)]);
        }
    }

    /// <summary>
    /// The interfaces the compositor serves: the core ones as libwayland-server has them, the rest written out from
    /// their protocols' XML, as the window's client side does.
    /// </summary>
    public static class Interfaces
    {
        public static readonly WlInterface* Compositor, Surface, Region, Callback, Subcompositor, Subsurface;
        public static readonly WlInterface* Seat, Pointer, Keyboard, Touch, Output, Buffer;
        public static readonly WlInterface* DataDeviceManager, DataDevice, DataSource, DataOffer;
        public static readonly WlInterface* WmBase, Positioner, XdgSurface, XdgToplevel, XdgPopup;
        public static readonly WlInterface* Dmabuf, DmabufParams, DmabufFeedback;
        public static readonly WlInterface* TextInputManager, TextInput;

        static Interfaces()
        {
            nint library = NativeLibrary.Load(Library);
            Compositor = Core(library, "wl_compositor_interface");
            Surface = Core(library, "wl_surface_interface");
            Region = Core(library, "wl_region_interface");
            Callback = Core(library, "wl_callback_interface");
            Subcompositor = Core(library, "wl_subcompositor_interface");
            Subsurface = Core(library, "wl_subsurface_interface");
            Seat = Core(library, "wl_seat_interface");
            Pointer = Core(library, "wl_pointer_interface");
            Keyboard = Core(library, "wl_keyboard_interface");
            Touch = Core(library, "wl_touch_interface");
            Output = Core(library, "wl_output_interface");
            Buffer = Core(library, "wl_buffer_interface");
            DataDeviceManager = Core(library, "wl_data_device_manager_interface");
            DataDevice = Core(library, "wl_data_device_interface");
            DataSource = Core(library, "wl_data_source_interface");
            DataOffer = Core(library, "wl_data_offer_interface");

            WmBase = Wl.Interface("xdg_wm_base", 3,
                ["destroy:", "create_positioner:n", "get_xdg_surface:no", "pong:u"], ["ping:u"]);
            Positioner = Wl.Interface("xdg_positioner", 3,
                [
                    "destroy:", "set_size:ii", "set_anchor_rect:iiii", "set_anchor:u", "set_gravity:u",
                    "set_constraint_adjustment:u", "set_offset:ii", "set_reactive:3", "set_parent_size:3ii",
                    "set_parent_configure:3u",
                ],
                []);
            XdgSurface = Wl.Interface("xdg_surface", 3,
                ["destroy:", "get_toplevel:n", "get_popup:n?oo", "set_window_geometry:iiii", "ack_configure:u"],
                ["configure:u"]);
            XdgToplevel = Wl.Interface("xdg_toplevel", 3,
                [
                    "destroy:", "set_parent:?o", "set_title:s", "set_app_id:s", "show_window_menu:ouii", "move:ou",
                    "resize:ouu", "set_max_size:ii", "set_min_size:ii", "set_maximized:", "unset_maximized:",
                    "set_fullscreen:?o", "unset_fullscreen:", "set_minimized:",
                ],
                ["configure:iia", "close:"]);
            XdgPopup = Wl.Interface("xdg_popup", 3,
                ["destroy:", "grab:ou", "reposition:3ou"],
                ["configure:iiii", "popup_done:", "repositioned:3u"]);
            Dmabuf = Wl.Interface("zwp_linux_dmabuf_v1", 4,
                ["destroy:", "create_params:n", "get_default_feedback:4n", "get_surface_feedback:4no"],
                ["format:u", "modifier:3uuu"]);
            DmabufParams = Wl.Interface("zwp_linux_buffer_params_v1", 4,
                ["destroy:", "add:huuuuu", "create:iiuu", "create_immed:2niiuu"],
                ["created:n", "failed:"]);
            DmabufFeedback = Wl.Interface("zwp_linux_dmabuf_feedback_v1", 4,
                ["destroy:"],
                [
                    "done:", "format_table:hu", "main_device:a", "tranche_done:", "tranche_target_device:a",
                    "tranche_formats:a", "tranche_flags:u",
                ]);
            Wl.EventMakes(DmabufParams, 0, Buffer);
            TextInputManager = Wl.Interface("zwp_text_input_manager_v3", 1, ["destroy:", "get_text_input:no"], []);
            TextInput = Wl.Interface("zwp_text_input_v3", 1,
                [
                    "destroy:", "enable:", "disable:", "set_surrounding_text:sii", "set_text_change_cause:u",
                    "set_content_type:uu", "set_cursor_rectangle:iiii", "commit:",
                ],
                [
                    "enter:o", "leave:o", "preedit_string:?sii", "commit_string:?s", "delete_surrounding_text:uu",
                    "done:u",
                ]);
        }

        private static WlInterface* Core(nint library, string name) =>
            (WlInterface*)NativeLibrary.GetExport(library, name);
    }
}
