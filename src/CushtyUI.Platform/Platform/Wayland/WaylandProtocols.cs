using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Wayland;

/// <summary>
/// The interfaces the Wayland backend speaks: the core ones from libwayland, the rest (xdg-shell, xdg-decoration,
/// viewporter, fractional-scale, cursor-shape, text-input-v3, wlr-layer-shell) written out from their protocols' XML.
/// </summary>
internal static unsafe class WaylandProtocols
{
    public static readonly WlInterface* Registry, Compositor, Surface, Seat, Pointer, Keyboard, Touch, Output;
    public static readonly WlInterface* DataDeviceManager, DataDevice, DataSource, Region;
    public static readonly WlInterface* WmBase, XdgSurface, XdgToplevel;
    public static readonly WlInterface* LayerShell, LayerSurface;
    public static readonly WlInterface* DecorationManager, Decoration;
    public static readonly WlInterface* Viewporter, Viewport;
    public static readonly WlInterface* BlurManager, Blur;
    public static readonly WlInterface* FractionalScaleManager, FractionalScale;
    public static readonly WlInterface* CursorShapeManager, CursorShapeDevice;
    public static readonly WlInterface* TextInputManager, TextInput;
    public static readonly WlInterface* OutputManager, XdgOutput;
    public static readonly WlInterface* Exporter, Exported;
    public static readonly WlInterface* Shm, ShmPool, Buffer, IconManager, Icon;
    public static readonly WlInterface* Activation, ActivationToken, WmDialog, Dialog;
    public static readonly WlInterface* PrimaryManager, PrimaryDevice, PrimaryOffer, PrimarySource;

    static WaylandProtocols()
    {
        nint library = NativeLibrary.Load(Wl.Client);
        Registry = Core(library, "wl_registry_interface");
        Compositor = Core(library, "wl_compositor_interface");
        Surface = Core(library, "wl_surface_interface");
        Region = Core(library, "wl_region_interface");
        Seat = Core(library, "wl_seat_interface");
        Pointer = Core(library, "wl_pointer_interface");
        Keyboard = Core(library, "wl_keyboard_interface");
        Touch = Core(library, "wl_touch_interface");
        Output = Core(library, "wl_output_interface");
        DataDeviceManager = Core(library, "wl_data_device_manager_interface");
        DataDevice = Core(library, "wl_data_device_interface");
        DataSource = Core(library, "wl_data_source_interface");
        Shm = Core(library, "wl_shm_interface");
        ShmPool = Core(library, "wl_shm_pool_interface");
        Buffer = Core(library, "wl_buffer_interface");

        WmBase = Wl.Interface("xdg_wm_base", 6,
            ["destroy:", "create_positioner:n", "get_xdg_surface:no", "pong:u"], ["ping:u"]);
        XdgSurface = Wl.Interface("xdg_surface", 6,
            ["destroy:", "get_toplevel:n", "get_popup:n?oo", "set_window_geometry:iiii", "ack_configure:u"],
            ["configure:u"]);
        XdgToplevel = Wl.Interface("xdg_toplevel", 6,
            [
                "destroy:", "set_parent:?o", "set_title:s", "set_app_id:s", "show_window_menu:ouii", "move:ou",
                "resize:ouu", "set_max_size:ii", "set_min_size:ii", "set_maximized:", "unset_maximized:",
                "set_fullscreen:?o", "unset_fullscreen:", "set_minimized:",
            ],
            ["configure:iia", "close:", "configure_bounds:4ii", "wm_capabilities:5a"]);
        LayerShell = Wl.Interface("zwlr_layer_shell_v1", 4, ["get_layer_surface:no?ous", "destroy:3"], []);
        LayerSurface = Wl.Interface("zwlr_layer_surface_v1", 4,
            [
                "set_size:uu", "set_anchor:u", "set_exclusive_zone:i", "set_margin:iiii",
                "set_keyboard_interactivity:u", "get_popup:o", "ack_configure:u", "destroy:", "set_layer:2u",
            ],
            ["configure:uuu", "closed:"]);
        DecorationManager = Wl.Interface("zxdg_decoration_manager_v1", 1,
            ["destroy:", "get_toplevel_decoration:no"], []);
        Decoration = Wl.Interface("zxdg_toplevel_decoration_v1", 1,
            ["destroy:", "set_mode:u", "unset_mode:"], ["configure:u"]);
        BlurManager = Wl.Interface("ext_background_effect_manager_v1", 1,
            ["destroy:", "get_background_effect:no"], ["capabilities:u"]);
        Blur = Wl.Interface("ext_background_effect_surface_v1", 1, ["destroy:", "set_blur_region:?o"], []);
        Viewporter = Wl.Interface("wp_viewporter", 1, ["destroy:", "get_viewport:no"], []);
        Viewport = Wl.Interface("wp_viewport", 1, ["destroy:", "set_source:ffff", "set_destination:ii"], []);
        FractionalScaleManager = Wl.Interface("wp_fractional_scale_manager_v1", 1,
            ["destroy:", "get_fractional_scale:no"], []);
        FractionalScale = Wl.Interface("wp_fractional_scale_v1", 1, ["destroy:"], ["preferred_scale:u"]);
        CursorShapeManager = Wl.Interface("wp_cursor_shape_manager_v1", 1,
            ["destroy:", "get_pointer:no", "get_tablet_tool_v2:no"], []);
        CursorShapeDevice = Wl.Interface("wp_cursor_shape_device_v1", 1, ["destroy:", "set_shape:uu"], []);
        OutputManager = Wl.Interface("zxdg_output_manager_v1", 3, ["destroy:", "get_xdg_output:no"], []);
        XdgOutput = Wl.Interface("zxdg_output_v1", 3,
            ["destroy:"],
            ["logical_position:ii", "logical_size:ii", "done:", "name:2s", "description:2s"]);
        Exporter = Wl.Interface("zxdg_exporter_v2", 1, ["destroy:", "export_toplevel:no"], []);
        Exported = Wl.Interface("zxdg_exported_v2", 1, ["destroy:"], ["handle:s"]);
        IconManager = Wl.Interface("xdg_toplevel_icon_manager_v1", 1,
            ["destroy:", "create_icon:n", "set_icon:o?o"], ["icon_size:i", "done:"]);
        Icon = Wl.Interface("xdg_toplevel_icon_v1", 1, ["destroy:", "set_name:s", "add_buffer:oi"], []);
        Activation = Wl.Interface("xdg_activation_v1", 1,
            ["destroy:", "get_activation_token:n", "activate:so"], []);
        ActivationToken = Wl.Interface("xdg_activation_token_v1", 1,
            ["set_serial:uo", "set_app_id:s", "set_surface:o", "commit:", "destroy:"], ["done:s"]);
        WmDialog = Wl.Interface("xdg_wm_dialog_v1", 1, ["destroy:", "get_xdg_dialog:no"], []);
        Dialog = Wl.Interface("xdg_dialog_v1", 1, ["destroy:", "set_modal:", "unset_modal:"], []);
        PrimaryManager = Wl.Interface("zwp_primary_selection_device_manager_v1", 1,
            ["create_source:n", "get_device:no", "destroy:"], []);
        PrimaryDevice = Wl.Interface("zwp_primary_selection_device_v1", 1,
            ["set_selection:?ou", "destroy:"], ["data_offer:n", "selection:?o"]);
        PrimaryOffer = Wl.Interface("zwp_primary_selection_offer_v1", 1, ["receive:sh", "destroy:"], ["offer:s"]);
        PrimarySource = Wl.Interface("zwp_primary_selection_source_v1", 1,
            ["offer:s", "destroy:"], ["send:sh", "cancelled:"]);
        Wl.EventMakes(PrimaryDevice, 0, PrimaryOffer);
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

    private static WlInterface* Core(nint library, string name) => (WlInterface*)NativeLibrary.GetExport(library, name);
}

/// <summary>What an object is, given to libwayland with its dispatcher, so one dispatcher serves them all.</summary>
internal enum WaylandObject
{
    Registry = 1,
    WmBase,
    XdgSurface,
    XdgToplevel,
    Surface,
    FractionalScale,
    Seat,
    Pointer,
    Keyboard,
    Touch,
    Output,
    DataDevice,
    DataOffer,
    DataSource,
    TextInput,
    XdgOutput,
    Ignored,
    Exported,
    ActivationToken,
    PrimaryDevice,
    PrimaryOffer,
    PrimarySource,
    BlurManager,
    LayerSurface,
}
