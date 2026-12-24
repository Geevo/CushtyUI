using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Sdl3;

/// <summary>
/// Moving a window with no system frame from a drag the app started (<see cref="IWindowControls.BeginMove"/>).
/// <para>SDL moves such a window only from its hit test, which takes the press itself, so the app never sees it: a
/// double click on the title bar couldn't maximise it. Instead the press goes to the app as any press does, and once
/// it has moved a few px the app hands it to the system here, as GTK does.</para>
/// <para>Wayland: <c>xdg_toplevel.move</c> needs the seat and the serial of the press, which SDL keeps to itself, so
/// we bind the seat a second time on a queue of our own and note the serial of each left press from its pointer
/// (the compositor sends every pointer object of the client the same events). X11: <c>_NET_WM_MOVERESIZE</c> to the
/// root window, as SDL's hit test does.</para>
/// </summary>
internal static unsafe class WindowMove
{
    private const string Wl = "libwayland-client.so.0";

    [StructLayout(LayoutKind.Explicit, Size = 8)]
    private struct WaylandArgument
    {
        [FieldOffset(0)] public uint Unsigned;
        [FieldOffset(0)] public nint Pointer;
    }

    [DllImport(Wl)]
    private static extern nint wl_display_create_queue(nint display);

    [DllImport(Wl)]
    private static extern nint wl_proxy_create_wrapper(nint proxy);

    [DllImport(Wl)]
    private static extern void wl_proxy_set_queue(nint proxy, nint queue);

    [DllImport(Wl)]
    private static extern uint wl_proxy_get_version(nint proxy);

    [DllImport(Wl)]
    private static extern nint wl_proxy_marshal_array_flags(
        nint proxy, uint opcode, void* iface, uint version, uint flags, WaylandArgument* args);

    [DllImport(Wl)]
    private static extern int wl_proxy_add_listener(nint proxy, void** implementation, nint data);

    [DllImport(Wl)]
    private static extern int wl_display_roundtrip_queue(nint display, nint queue);

    [DllImport(Wl)]
    private static extern int wl_display_dispatch_queue_pending(nint display, nint queue);

    [DllImport(Wl)]
    private static extern int wl_display_flush(nint display);

    [DllImport(Wl)]
    private static extern nint wl_proxy_get_listener(nint proxy);

    // Main thread only, as SDL's events are.
    private static nint s_display, s_queue, s_seat, s_pointer, s_compositor;
    private static void* s_seatIface, s_pointerIface, s_registryIface, s_compositorIface, s_regionIface;
    private static uint s_pressSerial;
    private static bool s_leftHeld;
    private static bool s_waylandTried;
    private static nint s_dataDeviceManager;
    private static void* s_dataDeviceManagerIface;

    /// <summary>The display, once <see cref="PrepareWayland"/> bound the seat; 0 before or where it can't.</summary>
    public static nint Display => s_display;

    /// <summary>Our seat (version 1), for requests that name it.</summary>
    public static nint Seat => s_seat;

    /// <summary>The serial of the last left press, as our pointer heard it.</summary>
    public static uint PressSerial => s_pressSerial;

    /// <summary>The left button is held, as our pointer heard it.</summary>
    public static bool LeftHeld => s_leftHeld;

    /// <summary>The <c>wl_data_device_manager</c> at version 3 (drag actions), or 0 where there's none.</summary>
    public static nint DataDeviceManager => s_dataDeviceManager;

    /// <summary>
    /// The compositor is KWin (it has a global only KWin has). KWin takes an <c>ack_configure</c> of a serial already
    /// acked without complaint, as wlroots doesn't (an error that ends the client): see <see cref="AckConfigure"/>.
    /// </summary>
    public static bool IsKWin { get; private set; }

    private const uint BtnLeft = 0x110;

    /// <summary>Binds the seat once, the first time a window opens on Wayland.</summary>
    public static void PrepareWayland(nint display)
    {
        if (s_waylandTried || display == 0)
        {
            return;
        }

        s_waylandTried = true;
        try
        {
            nint library = NativeLibrary.Load(Wl);
            s_registryIface = (void*)NativeLibrary.GetExport(library, "wl_registry_interface");
            s_seatIface = (void*)NativeLibrary.GetExport(library, "wl_seat_interface");
            s_pointerIface = (void*)NativeLibrary.GetExport(library, "wl_pointer_interface");
            s_compositorIface = (void*)NativeLibrary.GetExport(library, "wl_compositor_interface");
            s_regionIface = (void*)NativeLibrary.GetExport(library, "wl_region_interface");
            s_dataDeviceManagerIface = (void*)NativeLibrary.GetExport(library, "wl_data_device_manager_interface");
            s_display = display;
            s_queue = wl_display_create_queue(display);
            nint wrapper = wl_proxy_create_wrapper(display);
            wl_proxy_set_queue(wrapper, s_queue);
            WaylandArgument argument = default; // wl_display.get_registry(new_id)
            uint version = wl_proxy_get_version(wrapper);
            nint registry = wl_proxy_marshal_array_flags(wrapper, 1, s_registryIface, version, 0, &argument);
            void** registryListener = (void**)NativeMemory.Alloc(2, (nuint)sizeof(void*));
            registryListener[0] = (delegate* unmanaged<nint, nint, uint, byte*, uint, void>)&OnGlobal;
            registryListener[1] = (delegate* unmanaged<nint, nint, uint, void>)&OnGlobalRemove;
            wl_proxy_add_listener(registry, registryListener, 0);
            wl_display_roundtrip_queue(display, s_queue); // binds the first seat and the compositor
            wl_display_roundtrip_queue(display, s_queue); // its capabilities: gets its pointer
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            s_display = 0;
        }
    }

    /// <summary>Takes our pointer's events off its queue (with every batch, so the queue doesn't grow).</summary>
    public static void Drain()
    {
        if (s_queue != 0)
        {
            wl_display_dispatch_queue_pending(s_display, s_queue);
        }
    }

    public static bool WaylandMove(nint xdgToplevel)
    {
        if (s_pointer == 0 || xdgToplevel == 0)
        {
            return false;
        }

        Drain();
        if (s_pressSerial == 0)
        {
            return false;
        }

        WaylandArgument* args = stackalloc WaylandArgument[2]; // xdg_toplevel.move(seat, serial)
        args[0].Pointer = s_seat;
        args[1].Unsigned = s_pressSerial;
        wl_proxy_marshal_array_flags(xdgToplevel, 5, null, wl_proxy_get_version(xdgToplevel), 0, args);
        wl_display_flush(s_display);
        return true;
    }

    private static bool Is(byte* name, ReadOnlySpan<byte> want)
    {
        for (int i = 0; i < want.Length; i++)
        {
            if (name[i] != want[i])
            {
                return false;
            }
        }

        return name[want.Length] == 0;
    }

    [UnmanagedCallersOnly]
    private static void OnGlobal(nint data, nint registry, uint name, byte* interfaceName, uint version)
    {
        if (Is(interfaceName, "org_kde_kwin_slide_manager"u8))
        {
            IsKWin = true;
        }

        if (s_compositor == 0 && Is(interfaceName, "wl_compositor"u8))
        {
            WaylandArgument* arguments = stackalloc WaylandArgument[4]; // wl_registry.bind: version 1 has create_region
            arguments[0].Unsigned = name;
            arguments[1].Pointer = (nint)interfaceName;
            arguments[2].Unsigned = 1;
            arguments[3].Pointer = 0;
            s_compositor = wl_proxy_marshal_array_flags(registry, 0, s_compositorIface, 1, 0, arguments);
            return;
        }

        if (s_dataDeviceManager == 0 && version >= 3 && Is(interfaceName, "wl_data_device_manager"u8))
        {
            WaylandArgument* arguments = stackalloc WaylandArgument[4]; // version 3: set_actions and dnd_finished
            arguments[0].Unsigned = name;
            arguments[1].Pointer = (nint)interfaceName;
            arguments[2].Unsigned = 3;
            arguments[3].Pointer = 0;
            s_dataDeviceManager = wl_proxy_marshal_array_flags(
                registry, 0, s_dataDeviceManagerIface, 3, 0, arguments);
            return;
        }

        if (s_seat != 0 || !Is(interfaceName, "wl_seat"u8))
        {
            return;
        }

        WaylandArgument* args = stackalloc WaylandArgument[4]; // wl_registry.bind(name, interface, version, new_id)
        args[0].Unsigned = name;
        args[1].Pointer = (nint)interfaceName;
        args[2].Unsigned = 1; // version 1: capabilities only, and a pointer with five events
        args[3].Pointer = 0;
        s_seat = wl_proxy_marshal_array_flags(registry, 0, s_seatIface, 1, 0, args);
        void** seatListener = (void**)NativeMemory.Alloc(2, (nuint)sizeof(void*));
        seatListener[0] = (delegate* unmanaged<nint, nint, uint, void>)&OnCapabilities;
        seatListener[1] = (delegate* unmanaged<nint, nint, void>)&Ignore; // name (version 2), never sent at 1
        wl_proxy_add_listener(s_seat, seatListener, 0);
    }

    [UnmanagedCallersOnly]
    private static void OnGlobalRemove(nint data, nint registry, uint name)
    {
    }

    [UnmanagedCallersOnly]
    private static void Ignore(nint data, nint proxy)
    {
    }

    [UnmanagedCallersOnly]
    private static void OnCapabilities(nint data, nint seat, uint capabilities)
    {
        if (s_pointer != 0 || (capabilities & 1) == 0)
        {
            return; // WL_SEAT_CAPABILITY_POINTER
        }

        WaylandArgument argument = default; // wl_seat.get_pointer(new_id)
        s_pointer = wl_proxy_marshal_array_flags(seat, 0, s_pointerIface, 1, 0, &argument);
        // Version 1's events: enter, leave, motion, button, axis; the rest are never sent at version 1.
        const int Events = 11;
        void** listener = (void**)NativeMemory.Alloc(Events, (nuint)sizeof(void*));
        listener[0] = (delegate* unmanaged<nint, nint, uint, nint, int, int, void>)&OnEnter;
        listener[1] = (delegate* unmanaged<nint, nint, uint, nint, void>)&OnLeave;
        listener[2] = (delegate* unmanaged<nint, nint, uint, int, int, void>)&OnMotion;
        listener[3] = (delegate* unmanaged<nint, nint, uint, uint, uint, uint, void>)&OnButton;
        listener[4] = (delegate* unmanaged<nint, nint, uint, uint, int, void>)&OnAxis;
        for (int i = 5; i < Events; i++)
        {
            listener[i] = (delegate* unmanaged<nint, nint, void>)&Ignore;
        }

        wl_proxy_add_listener(s_pointer, listener, 0);
    }

    [UnmanagedCallersOnly]
    private static void OnEnter(nint data, nint pointer, uint serial, nint surface, int x, int y)
    {
    }

    [UnmanagedCallersOnly]
    private static void OnLeave(nint data, nint pointer, uint serial, nint surface)
    {
    }

    [UnmanagedCallersOnly]
    private static void OnMotion(nint data, nint pointer, uint time, int x, int y)
    {
    }

    [UnmanagedCallersOnly]
    private static void OnAxis(nint data, nint pointer, uint time, uint axis, int value)
    {
    }

    [UnmanagedCallersOnly]
    private static void OnButton(nint data, nint pointer, uint serial, uint time, uint button, uint state)
    {
        if (button == BtnLeft)
        {
            s_leftHeld = state == 1;
            if (s_leftHeld)
            {
                s_pressSerial = serial;
            }
        }
    }

    // A frame of our own on Wayland -----------------------------------------------------------------------------
    // The surface is the window plus a margin on each side where the app draws its shadow, as Chromium and GTK do:
    // xdg_surface.set_window_geometry says where the window is in it, and the input region reaches a little past
    // the window so the edge can be taken from outside it, as with the system's frames. The compositor sizes the
    // window by its geometry (configure, interactive resize, maximize), while SDL takes a configure's size as the
    // surface's; so SDL's xdg_toplevel listener is wrapped and each configure grows by the margin before SDL sees it.

    private static void** s_toplevelListener;
    private static delegate* unmanaged<nint, nint, int, int, nint, void> s_sdlConfigure;
    private static readonly Dictionary<nint, Sdl3Window> FramedWindows = [];

    /// <summary>
    /// Routes the compositor's configures of <paramref name="toplevel"/> through <paramref name="window"/> before
    /// SDL's handler. False where it can't (not SDL's own xdg_toplevel, or a libwayland laid out differently).
    /// </summary>
    public static bool HookToplevel(nint toplevel, Sdl3Window window)
    {
        if (toplevel == 0 || s_compositor == 0)
        {
            return false;
        }

        nint sdl = wl_proxy_get_listener(toplevel);
        // wl_proxy starts with wl_object { interface, implementation, id }: the listener is its second pointer.
        if (sdl == 0 || *(nint*)(toplevel + sizeof(nint)) != sdl)
        {
            return false;
        }

        void* iface = *(void**)toplevel;
        // wl_interface: name, version, method_count, methods, event_count
        int events = *(int*)((byte*)iface + (2 * sizeof(nint)) + (2 * sizeof(int)));
        if (events is < 1 or > 4)
        {
            return false; // SDL's listener has four: configure, close, configure_bounds, wm_capabilities
        }

        if (s_toplevelListener == null)
        {
            s_toplevelListener = (void**)NativeMemory.AllocZeroed(4, (nuint)sizeof(void*));
            for (int i = 0; i < events; i++)
            {
                s_toplevelListener[i] = ((void**)sdl)[i];
            }

            s_sdlConfigure = (delegate* unmanaged<nint, nint, int, int, nint, void>)((void**)sdl)[0];
            s_toplevelListener[0] = (delegate* unmanaged<nint, nint, int, int, nint, void>)&OnToplevelConfigure;
            if (events == 4)
            {
                s_sdlCapabilities = (delegate* unmanaged<nint, nint, nint, void>)((void**)sdl)[3];
                s_toplevelListener[3] = (delegate* unmanaged<nint, nint, nint, void>)&OnWmCapabilities;
            }
        }
        else if (((void**)sdl)[0] != s_sdlConfigure)
        {
            return false;
        }

        FramedWindows[toplevel] = window;
        *(nint*)(toplevel + sizeof(nint)) = (nint)s_toplevelListener;
        return true;
    }

    public static void Unhook(nint toplevel)
    {
        if (FramedWindows.Remove(toplevel, out Sdl3Window? window) && window.XdgSurface != 0)
        {
            WindowsBySurface.Remove(window.XdgSurface);
        }
    }

    // The xdg_surface's configures too, for their serials (SDL's handler first, as it is SDL's to ack them).
    private static void** s_surfaceListener;
    private static delegate* unmanaged<nint, nint, uint, void> s_sdlSurfaceConfigure;
    private static readonly Dictionary<nint, Sdl3Window> WindowsBySurface = [];

    /// <summary>Tells <paramref name="window"/> each configure's serial. False where it can't.</summary>
    public static bool HookSurface(nint xdgSurface, Sdl3Window window)
    {
        if (xdgSurface == 0)
        {
            return false;
        }

        nint sdl = wl_proxy_get_listener(xdgSurface);
        if (sdl == 0 || *(nint*)(xdgSurface + sizeof(nint)) != sdl)
        {
            return false;
        }

        void* iface = *(void**)xdgSurface;
        int events = *(int*)((byte*)iface + (2 * sizeof(nint)) + (2 * sizeof(int)));
        if (events != 1)
        {
            return false; // xdg_surface has one event: configure(serial)
        }

        if (s_surfaceListener == null)
        {
            s_sdlSurfaceConfigure = (delegate* unmanaged<nint, nint, uint, void>)((void**)sdl)[0];
            s_surfaceListener = (void**)NativeMemory.AllocZeroed(1, (nuint)sizeof(void*));
            s_surfaceListener[0] = (delegate* unmanaged<nint, nint, uint, void>)&OnSurfaceConfigure;
        }
        else if (((void**)sdl)[0] != s_sdlSurfaceConfigure)
        {
            return false;
        }

        WindowsBySurface[xdgSurface] = window;
        *(nint*)(xdgSurface + sizeof(nint)) = (nint)s_surfaceListener;
        return true;
    }

    [UnmanagedCallersOnly]
    private static void OnSurfaceConfigure(nint data, nint xdgSurface, uint serial)
    {
        s_sdlSurfaceConfigure(data, xdgSurface, serial);
        if (WindowsBySurface.TryGetValue(xdgSurface, out Sdl3Window? window))
        {
            window.OnSurfaceConfigure(serial);
        }
    }

    /// <summary><c>xdg_surface.ack_configure(serial)</c>, from either thread.</summary>
    public static void AckConfigure(nint xdgSurface, uint serial)
    {
        WaylandArgument argument = default;
        argument.Unsigned = serial;
        wl_proxy_marshal_array_flags(xdgSurface, 4, null, wl_proxy_get_version(xdgSurface), 0, &argument);
    }

    [UnmanagedCallersOnly]
    private static void OnToplevelConfigure(nint data, nint toplevel, int width, int height, nint states)
    {
        // xdg_toplevel states: maximized 1, fullscreen 2, tiled left/right/top/bottom 5 to 8. Any of them: no margin.
        // Resizing 3: the edge is being dragged.
        bool floating = true, resizing = false;
        if (states != 0)
        {
            nuint size = *(nuint*)states;
            uint* state = *(uint**)(states + (2 * sizeof(nuint)));
            for (nuint i = 0; i < size / 4; i++)
            {
                if (state[i] is 1 or 2 or >= 5 and <= 8)
                {
                    floating = false;
                }

                if (state[i] == 3)
                {
                    resizing = true;
                }
            }
        }

        FramedWindows.TryGetValue(toplevel, out Sdl3Window? window);
        window?.OnConfigure(ref width, ref height, floating, resizing);
        s_sdlConfigure(data, toplevel, width, height, states);
    }

    private static delegate* unmanaged<nint, nint, nint, void> s_sdlCapabilities;

    // xdg_toplevel.wm_capabilities(array of uint32): what the compositor lets the window do, sent as the toplevel is
    // made and again when it changes. SDL's handler first, as it keeps them too (a minimise it would refuse).
    [UnmanagedCallersOnly]
    private static void OnWmCapabilities(nint data, nint toplevel, nint capabilities)
    {
        s_sdlCapabilities(data, toplevel, capabilities);
        if (capabilities == 0 || !FramedWindows.TryGetValue(toplevel, out Sdl3Window? window))
        {
            return;
        }

        nuint size = *(nuint*)capabilities;
        uint* values = *(uint**)(capabilities + (2 * sizeof(nuint)));
        window.OnCapabilities(ParseCapabilities(new ReadOnlySpan<uint>(values, (int)(size / 4))));
    }

    /// <summary>
    /// <c>xdg_toplevel.wm_capabilities</c>' values as flags: window_menu 1, maximize 2, fullscreen 3, minimize 4.
    /// </summary>
    internal static WindowCapabilities ParseCapabilities(ReadOnlySpan<uint> values)
    {
        WindowCapabilities capabilities = WindowCapabilities.None;
        foreach (uint value in values)
        {
            capabilities |= value switch
            {
                1 => WindowCapabilities.WindowMenu,
                2 => WindowCapabilities.Maximize,
                3 => WindowCapabilities.FullScreen,
                4 => WindowCapabilities.Minimize,
                _ => WindowCapabilities.None,
            };
        }

        return capabilities;
    }

    // Where SDL 3.4 keeps what it heard before the hook went in (the first wm_capabilities comes before the first
    // configure, which SDL takes in SDL_ShowWindow): SDL_Window's props and internal, and in SDL_WindowData its
    // sdlwindow, surface, xdg surface and toplevel, shell surface type and wm_caps, x64 and arm64 alike.
    private const int SdlWindowProps = 376, SdlWindowInternal = 392;
    private const int DataSurface = 16, DataXdgSurface = 56, DataToplevel = 64, DataShellType = 88, DataCaps = 96;
    private const int ShellXdgToplevel = 1; // WAYLAND_SHELL_SURFACE_TYPE_XDG_TOPLEVEL

    /// <summary>
    /// What the compositor said the window may do before <see cref="HookToplevel"/>, read from SDL's own window, or
    /// null where SDL's isn't laid out as this expects: every pointer it knows is checked first.
    /// </summary>
    public static WindowCapabilities? SdlCapabilities(nint sdlWindow, nint surface, nint xdgSurface, nint toplevel)
    {
        if (sdlWindow == 0 || surface == 0 || xdgSurface == 0 || toplevel == 0 || sizeof(nint) != 8)
        {
            return null;
        }

        byte* window = (byte*)sdlWindow;
        if (*(uint*)window != Sdl.SDL_GetWindowID(sdlWindow)
            || *(uint*)(window + SdlWindowProps) != Sdl.SDL_GetWindowProperties(sdlWindow))
        {
            return null;
        }

        byte* data = *(byte**)(window + SdlWindowInternal);
        if (data == null
            || *(nint*)data != sdlWindow
            || *(nint*)(data + DataSurface) != surface
            || *(nint*)(data + DataXdgSurface) != xdgSurface
            || *(nint*)(data + DataToplevel) != toplevel
            || *(int*)(data + DataShellType) != ShellXdgToplevel)
        {
            return null;
        }

        uint caps = *(uint*)(data + DataCaps);
        return caps > (uint)WindowCapabilities.All ? null : (WindowCapabilities)caps;
    }

    /// <summary>
    /// Where the window is in its surface (logical px), and the input region round it (null: all of it).
    /// </summary>
    public static void SetFrame(nint xdgSurface, nint surface, int x, int y, int width, int height, int reach)
    {
        if (s_compositor == 0 || xdgSurface == 0 || surface == 0)
        {
            return;
        }

        // xdg_surface.set_window_geometry(x, y, width, height)
        WaylandArgument* arguments = stackalloc WaylandArgument[4];
        arguments[0].Unsigned = (uint)x;
        arguments[1].Unsigned = (uint)y;
        arguments[2].Unsigned = (uint)width;
        arguments[3].Unsigned = (uint)height;
        wl_proxy_marshal_array_flags(xdgSurface, 3, null, wl_proxy_get_version(xdgSurface), 0, arguments);
        nint region = 0;
        if (x > 0 || y > 0)
        {
            WaylandArgument newId = default; // wl_compositor.create_region(new_id)
            region = wl_proxy_marshal_array_flags(s_compositor, 1, s_regionIface, 1, 0, &newId);
            arguments[0].Unsigned = (uint)(x - reach); // wl_region.add(x, y, width, height)
            arguments[1].Unsigned = (uint)(y - reach);
            arguments[2].Unsigned = (uint)(width + (2 * reach));
            arguments[3].Unsigned = (uint)(height + (2 * reach));
            wl_proxy_marshal_array_flags(region, 1, null, 1, 0, arguments);
        }

        WaylandArgument inputRegion = default; // wl_surface.set_input_region(region), null for the whole surface
        inputRegion.Pointer = region;
        wl_proxy_marshal_array_flags(surface, 5, null, wl_proxy_get_version(surface), 0, &inputRegion);
        if (region != 0)
        {
            wl_proxy_marshal_array_flags(region, 0, null, 1, 1, null); // wl_region.destroy (WL_MARSHAL_FLAG_DESTROY)
        }

        wl_display_flush(s_display);
    }

    // X11 -------------------------------------------------------------------------------------------------------

    private const string X11Lib = "libX11.so.6";

    [DllImport(X11Lib)]
    private static extern nint XInternAtom(nint display, byte* name, int onlyIfExists);

    [DllImport(X11Lib)]
    private static extern nint XDefaultRootWindow(nint display);

    [DllImport(X11Lib)]
    private static extern int XUngrabPointer(nint display, nint time);

    [DllImport(X11Lib)]
    private static extern int XSendEvent(nint display, nint window, int propagate, nint mask, void* xEvent);

    [DllImport(X11Lib)]
    private static extern int XFlush(nint display);

    [StructLayout(LayoutKind.Sequential)]
    private struct XClientMessageEvent
    {
        public int Type;
        public nuint Serial;
        public int SendEvent;
        public nint Display;
        public nint Window;
        public nint MessageType;
        public int Format;
        public nint L0, L1, L2, L3, L4;
    }

    public static bool X11Move(nint display, nint window, int rootX, int rootY)
    {
        if (display == 0 || window == 0)
        {
            return false;
        }

        try
        {
            nint atom;
            fixed (byte* atomName = "_NET_WM_MOVERESIZE\0"u8)
            {
                atom = XInternAtom(display, atomName, 0);
            }

            XClientMessageEvent* platformEvent = stackalloc XClientMessageEvent[2]; // XEvent is 192 bytes; ours is 96
            new Span<byte>(platformEvent, 2 * sizeof(XClientMessageEvent)).Clear();
            platformEvent->Type = 33; // ClientMessage
            platformEvent->Window = window;
            platformEvent->MessageType = atom;
            platformEvent->Format = 32;
            platformEvent->L0 = rootX;
            platformEvent->L1 = rootY;
            platformEvent->L2 = 8; // _NET_WM_MOVERESIZE_MOVE
            platformEvent->L3 = 1; // the left button
            platformEvent->L4 = 1; // from an application
            XUngrabPointer(display, 0);
            // SubstructureRedirect | SubstructureNotify
            XSendEvent(display, XDefaultRootWindow(display), 0, (1 << 20) | (1 << 19), platformEvent);
            XFlush(display);
            return true;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }
}
