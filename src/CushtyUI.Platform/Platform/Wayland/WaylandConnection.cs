using System.Diagnostics;
using System.Runtime.InteropServices;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.Wayland;

/// <summary>
/// The app's one connection to the Wayland compositor, on the main thread: the globals, the seat and its input, the
/// outputs, and the wait for events. Every object's events come through <see cref="Dispatch"/>, which hands them to
/// the window or the input they're for; what they mean is queued as <see cref="PlatformEvent"/>s.
/// </summary>
internal static unsafe partial class WaylandConnection
{
    public static nint Display { get; private set; }
    public static nint Compositor, WmBase, Seat, DataDeviceManager, DecorationManager, Viewporter, Exporter;
    public static nint BlurManager, LayerShell;
    public static nint Shm, IconManager, Activation, WmDialog, PrimaryManager;
    public static nint FractionalScaleManager, CursorShapeManager, TextInputManager, OutputManager;
    private static uint s_seatVersion;
    private static int s_displayFd = -1, s_wakeFd = -1;
    private static bool s_tried;

    /// <summary>The compositor is KWin (only KWin has this global).</summary>
    public static bool IsKWin { get; private set; }

    public static readonly Queue<PlatformEvent> Pending = new();
    public static readonly Dictionary<uint, WaylandWindow> Windows = [];
    private static readonly Dictionary<nint, WaylandWindow> WindowsBySurface = [];

    private sealed class OutputInfo
    {
        public string Name = "", Description = "";
        public float RefreshRate;
        public int Scale = 1;
        public int ModeWidth, LogicalWidth;
        public uint Global; // its name in the registry
        public bool Unplugged;
    }

    private static readonly Dictionary<nint, OutputInfo> Outputs = [];

    /// <summary>Connects once; false where there's no compositor (the caller tries X11).</summary>
    public static bool Connect()
    {
        if (s_tried)
        {
            return Display != 0;
        }

        s_tried = true;
        try
        {
            Display = Wl.wl_display_connect(null);
        }
        catch (DllNotFoundException)
        {
            return false;
        }

        if (Display == 0)
        {
            return false;
        }

        s_displayFd = Wl.wl_display_get_fd(Display);
        const int NonBlockingCloseOnExec = 0x800 | 0x80000; // EFD_NONBLOCK | EFD_CLOEXEC
        s_wakeFd = Libc.eventfd(0, NonBlockingCloseOnExec);
        s_registry = Wl.Create(Display, 1, WaylandProtocols.Registry, [default]); // wl_display.get_registry
        Listen(s_registry, WaylandObject.Registry);
        Wl.wl_display_roundtrip(Display); // the globals
        Wl.wl_display_roundtrip(Display); // the seat's capabilities, the outputs' modes and names
        if (Compositor == 0 || WmBase == 0)
        {
            Wl.wl_display_disconnect(Display);
            Display = 0;
            return false;
        }

        return true;
    }

    public static void Listen(nint proxy, WaylandObject kind, uint windowId = 0)
    {
        if (proxy != 0)
        {
            Wl.wl_proxy_add_dispatcher(proxy, &Dispatch, (nint)kind, (nint)windowId);
        }
    }

    public static void AddWindow(WaylandWindow window, nint surface)
    {
        Windows[window.Id] = window;
        WindowsBySurface[surface] = window;
    }

    public static void RemoveWindow(WaylandWindow window, nint surface)
    {
        Windows.Remove(window.Id);
        WindowsBySurface.Remove(surface);
        ForgetFocus(window);
        if (Windows.Count == 0)
        {
            Pending.Clear();
        }
    }

    public static WaylandWindow? BySurface(nint surface) =>
        surface != 0 && WindowsBySurface.TryGetValue(surface, out WaylandWindow? window) ? window : null;

    public static void Enqueue(in PlatformEvent platformEvent) => Pending.Enqueue(platformEvent);

    // One dispatcher for every object: kind is what it is, its user data the window it belongs to.
    [UnmanagedCallersOnly]
    private static int Dispatch(nint kind, nint proxy, uint opcode, WlMessage* message, WlArgument* args)
    {
        try
        {
            var window = (uint)Wl.wl_proxy_get_user_data(proxy);
            switch ((WaylandObject)kind)
            {
                case WaylandObject.Registry:
                    OnRegistry(opcode, args);
                    break;
                case WaylandObject.WmBase when opcode == 0:
                    Wl.Request(proxy, 3, [args[0]]); // ping → pong
                    break;
                case WaylandObject.XdgSurface:
                case WaylandObject.XdgToplevel:
                case WaylandObject.LayerSurface:
                case WaylandObject.Surface:
                case WaylandObject.FractionalScale:
                case WaylandObject.Exported:
                case WaylandObject.ActivationToken:
                    if (Windows.TryGetValue(window, out WaylandWindow? target))
                    {
                        target.OnEvent((WaylandObject)kind, opcode, args);
                    }

                    break;
                case WaylandObject.BlurManager when opcode == 0:
                    OnBlurCapabilities(args[0].Unsigned);
                    break;
                case WaylandObject.Seat:
                    OnSeat(opcode, args);
                    break;
                case WaylandObject.Pointer:
                    OnPointer(opcode, args);
                    break;
                case WaylandObject.Keyboard:
                    OnKeyboard(opcode, args);
                    break;
                case WaylandObject.Touch:
                    OnTouch(opcode, args);
                    break;
                case WaylandObject.Output:
                    OnOutput(proxy, opcode, args);
                    break;
                case WaylandObject.XdgOutput when opcode == 1: // logical_size(width, height)
                    if (Outputs.TryGetValue(Wl.wl_proxy_get_user_data(proxy), out OutputInfo? info))
                    {
                        info.LogicalWidth = args[0].Int;
                    }

                    break;
                case WaylandObject.DataDevice:
                    OnDataDevice(opcode, args);
                    break;
                case WaylandObject.DataOffer:
                    OnDataOffer(proxy, opcode, args);
                    break;
                case WaylandObject.DataSource:
                    OnDataSource(proxy, opcode, args);
                    break;
                case WaylandObject.TextInput:
                    OnTextInput(opcode, args);
                    break;
                case WaylandObject.PrimaryDevice:
                    OnPrimaryDevice(opcode, args);
                    break;
                case WaylandObject.PrimaryOffer:
                    OnPrimaryOffer(proxy, opcode, args);
                    break;
                case WaylandObject.PrimarySource:
                    OnPrimarySource(proxy, opcode, args);
                    break;
                default:
                    break;
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("[cushtyui] wayland event: " + error);
        }

        return 0;
    }

    private static void OnRegistry(uint opcode, WlArgument* args)
    {
        uint name = args[0].Unsigned;
        if (opcode != 0)
        {
            OnGlobalRemoved(name);
            return;
        }

        var interfaceName = (byte*)args[1].Pointer;
        uint version = args[2].Unsigned;
        if (Wl.Is(interfaceName, "wl_compositor"u8))
        {
            Compositor = Bind(name, WaylandProtocols.Compositor, version, 6);
        }
        else if (Wl.Is(interfaceName, "xdg_wm_base"u8))
        {
            // 6 for the suspended state, which says the window can't be seen (minimised, say).
            WmBase = Bind(name, WaylandProtocols.WmBase, version, 6);
            Listen(WmBase, WaylandObject.WmBase);
        }
        else if (Wl.Is(interfaceName, "wl_seat"u8) && Seat == 0)
        {
            s_seatVersion = Math.Min(version, 8);
            Seat = Bind(name, WaylandProtocols.Seat, version, 8);
            Listen(Seat, WaylandObject.Seat);
        }
        else if (Wl.Is(interfaceName, "wl_output"u8))
        {
            nint output = Bind(name, WaylandProtocols.Output, version, 4);
            Outputs[output] = new OutputInfo { Global = name };
            Listen(output, WaylandObject.Output);
            WatchLogicalSize(output);
            WakeLayers();
        }
        else if (Wl.Is(interfaceName, "wl_data_device_manager"u8))
        {
            DataDeviceManager = Bind(name, WaylandProtocols.DataDeviceManager, version, 3);
        }
        else if (Wl.Is(interfaceName, "zwlr_layer_shell_v1"u8))
        {
            LayerShell = Bind(name, WaylandProtocols.LayerShell, version, 4);
        }
        else if (Wl.Is(interfaceName, "zxdg_decoration_manager_v1"u8))
        {
            DecorationManager = Bind(name, WaylandProtocols.DecorationManager, version, 1);
        }
        else if (Wl.Is(interfaceName, "wp_viewporter"u8))
        {
            Viewporter = Bind(name, WaylandProtocols.Viewporter, version, 1);
        }
        else if (Wl.Is(interfaceName, "wp_fractional_scale_manager_v1"u8))
        {
            FractionalScaleManager = Bind(name, WaylandProtocols.FractionalScaleManager, version, 1);
        }
        else if (Wl.Is(interfaceName, "wp_cursor_shape_manager_v1"u8))
        {
            CursorShapeManager = Bind(name, WaylandProtocols.CursorShapeManager, version, 1);
        }
        else if (Wl.Is(interfaceName, "zxdg_output_manager_v1"u8))
        {
            OutputManager = Bind(name, WaylandProtocols.OutputManager, version, 3);
            foreach (nint output in Outputs.Keys)
            {
                WatchLogicalSize(output);
            }
        }
        else if (Wl.Is(interfaceName, "wl_shm"u8))
        {
            Shm = Bind(name, WaylandProtocols.Shm, version, 1);
        }
        else if (Wl.Is(interfaceName, "xdg_toplevel_icon_manager_v1"u8))
        {
            IconManager = Bind(name, WaylandProtocols.IconManager, version, 1);
        }
        else if (Wl.Is(interfaceName, "xdg_activation_v1"u8))
        {
            Activation = Bind(name, WaylandProtocols.Activation, version, 1);
        }
        else if (Wl.Is(interfaceName, "xdg_wm_dialog_v1"u8))
        {
            WmDialog = Bind(name, WaylandProtocols.WmDialog, version, 1);
        }
        else if (Wl.Is(interfaceName, "zwp_primary_selection_device_manager_v1"u8))
        {
            PrimaryManager = Bind(name, WaylandProtocols.PrimaryManager, version, 1);
        }
        else if (Wl.Is(interfaceName, "ext_background_effect_manager_v1"u8))
        {
            BlurManager = Bind(name, WaylandProtocols.BlurManager, version, 1);
            Listen(BlurManager, WaylandObject.BlurManager);
        }
        else if (Wl.Is(interfaceName, "zxdg_exporter_v2"u8))
        {
            Exporter = Bind(name, WaylandProtocols.Exporter, version, 1);
        }
        else if (Wl.Is(interfaceName, "zwp_text_input_manager_v3"u8))
        {
            TextInputManager = Bind(name, WaylandProtocols.TextInputManager, version, 1);
        }
        else if (Wl.Is(interfaceName, "org_kde_kwin_server_decoration_manager"u8))
        {
            IsKWin = true;
        }
    }

    // An output unplugged keeps its last name, for the windows that were on it.
    private static void OnGlobalRemoved(uint name)
    {
        foreach (OutputInfo output in Outputs.Values)
        {
            output.Unplugged |= output.Global == name;
        }
    }

    /// <summary>A screen is plugged in.</summary>
    public static bool HasOutput
    {
        get
        {
            foreach (OutputInfo output in Outputs.Values)
            {
                if (!output.Unplugged)
                {
                    return true;
                }
            }

            return false;
        }
    }

    // A screen was plugged in: a layer that had none is shown on it, after the batch.
    private static void WakeLayers()
    {
        foreach (WaylandWindow window in Windows.Values)
        {
            if (window.IsLayer)
            {
                Enqueue(new PlatformEvent { Kind = PlatformEventKind.Wake, WindowId = window.Id });
            }
        }
    }

    /// <summary>The compositor blurs what is behind a surface that asks, now (it may stop, and say so).</summary>
    public static bool BlursBehind { get; private set; }

    // What the compositor can do behind a surface, said as it's bound and again when the user turns blur on or off.
    private static void OnBlurCapabilities(uint capabilities)
    {
        const uint Blur = 1;
        bool blurs = (capabilities & Blur) != 0;
        if (blurs == BlursBehind)
        {
            return;
        }

        BlursBehind = blurs;
        foreach (WaylandWindow window in Windows.Values)
        {
            Enqueue(new PlatformEvent { Kind = PlatformEventKind.WindowStateChanged, WindowId = window.Id });
        }
    }

    // wl_registry.bind(name, interface, version, new_id): the new object at the lower of the two versions.
    private static nint Bind(uint name, WlInterface* made, uint offered, uint wanted)
    {
        uint version = Math.Min(offered, wanted);
        WlArgument* args = stackalloc WlArgument[4];
        args[0] = WlArgument.Of(name);
        args[1] = WlArgument.Of((nint)made->Name);
        args[2] = WlArgument.Of(version);
        args[3] = default;
        return Wl.wl_proxy_marshal_array_flags(s_registry, 0, made, version, 0, args);
    }

    private static nint s_registry;

    private static void OnOutput(nint output, uint opcode, WlArgument* args)
    {
        OutputInfo info = Outputs[output];
        switch (opcode)
        {
            case 1 when (args[0].Unsigned & 1) != 0: // mode, the current one
                info.ModeWidth = args[1].Int;
                info.RefreshRate = args[3].Int / 1000f;
                break;
            case 3:
                info.Scale = args[0].Int;
                break;
            case 4:
                info.Name = Wl.Text((byte*)args[0].Pointer) ?? "";
                break;
            case 5:
                info.Description = Wl.Text((byte*)args[0].Pointer) ?? "";
                break;
            default:
                break;
        }
    }

    // xdg-output's logical size, from which the output's scale, fractional, is known before a window is on it.
    private static readonly HashSet<nint> Watched = [];

    private static void WatchLogicalSize(nint output)
    {
        if (OutputManager == 0 || !Watched.Add(output))
        {
            return;
        }

        nint xdgOutput = Wl.Create(OutputManager, 1, WaylandProtocols.XdgOutput, [default, WlArgument.Of(output)]);
        Wl.wl_proxy_add_dispatcher(xdgOutput, &Dispatch, (nint)WaylandObject.XdgOutput, output);
    }

    /// <summary>
    /// The scale of an output, or the first one's: its mode's width over its logical width (1.25 for 1920 px shown
    /// as 1536), else its integer scale. What a window opens at until the compositor tells it its own.
    /// </summary>
    public static float ScaleOf(nint output)
    {
        if (!Outputs.TryGetValue(output, out OutputInfo? info))
        {
            foreach (OutputInfo first in Outputs.Values)
            {
                info = first;
                break;
            }
        }

        if (info == null)
        {
            return 1;
        }

        return info.LogicalWidth > 0 && info.ModeWidth > 0
            ? MathF.Round(info.ModeWidth * 120f / info.LogicalWidth) / 120f
            : info.Scale;
    }

    /// <summary>The output's name for people ("Dell U2723QE" rather than "DP-1"), its refresh rate and scale.</summary>
    public static (string Name, float RefreshRate, int Scale) OutputOf(nint output)
    {
        if (!Outputs.TryGetValue(output, out OutputInfo? info))
        {
            foreach (OutputInfo first in Outputs.Values)
            {
                info = first;
                break;
            }
        }

        if (info == null)
        {
            return ("?", 0, 1);
        }

        string name = info.Description.Length > 0 ? info.Description : info.Name;
        return (name, info.RefreshRate, info.Scale);
    }

    /// <summary>Wakes the wait from any thread; what for is in each window's flags.</summary>
    public static void WakeFromAnyThread()
    {
        ulong one = 1;
        Libc.write(s_wakeFd, &one, sizeof(ulong));
    }

    /// <summary>
    /// The next event of any window, waiting up to <paramref name="timeoutMs"/> (negative: as long as it takes).
    /// </summary>
    public static bool WaitAny(out PlatformEvent platformEvent, int timeoutMs)
    {
        long deadline = timeoutMs < 0 ? long.MaxValue : Stopwatch.GetTimestamp() + (timeoutMs * TicksPerMs);
        while (true)
        {
            if (PollAny(out platformEvent))
            {
                return true;
            }

            long now = Stopwatch.GetTimestamp();
            long until = Math.Min(deadline, NextRepeat());
            if (now >= deadline)
            {
                return false;
            }

            int wait = until == long.MaxValue ? -1 : Math.Max(0, (int)Math.Ceiling((until - now) / (double)TicksPerMs));
            Read(wait);
        }
    }

    private static readonly long TicksPerMs = Stopwatch.Frequency / 1000;

    /// <summary>The next pending event of any window, if there is one, without waiting.</summary>
    public static bool PollAny(out PlatformEvent platformEvent)
    {
        if (Pending.Count == 0 && Display != 0)
        {
            Read(0);
        }

        return Pending.TryDequeue(out platformEvent);
    }

    // Reads what the compositor sent, waiting up to timeoutMs for some, and dispatches it; takes the wakes.
    private static void Read(int timeoutMs)
    {
        if (Display == 0)
        {
            Thread.Sleep(timeoutMs < 0 ? 100 : timeoutMs);
            return;
        }

        if (Wl.wl_display_dispatch_pending(Display) < 0)
        {
            Lost();
            return;
        }

        Repeat();
        TakeWakes();
        if (Pending.Count > 0)
        {
            timeoutMs = 0;
        }

        while (Wl.wl_display_prepare_read(Display) != 0)
        {
            Wl.wl_display_dispatch_pending(Display);
        }

        Wl.wl_display_flush(Display);
        PollFd* fds = stackalloc PollFd[2];
        fds[0] = new PollFd { Fd = s_displayFd, Events = Libc.PollIn };
        fds[1] = new PollFd { Fd = s_wakeFd, Events = Libc.PollIn };
        if (Libc.poll(fds, 2, timeoutMs) > 0 && (fds[0].Revents & Libc.PollIn) != 0)
        {
            Wl.wl_display_read_events(Display);
        }
        else
        {
            Wl.wl_display_cancel_read(Display);
        }

        if (Wl.wl_display_dispatch_pending(Display) < 0)
        {
            Lost();
            return;
        }

        if ((fds[1].Revents & Libc.PollIn) != 0)
        {
            ulong count;
            Libc.read(s_wakeFd, &count, sizeof(ulong));
        }

        TakeWakes();
        Repeat();
    }

    private static void TakeWakes()
    {
        foreach (WaylandWindow window in Windows.Values)
        {
            window.TakeWakes();
        }
    }

    private static bool s_lost;

    // The compositor went away or ended the connection over a protocol error: the app can only quit.
    private static void Lost()
    {
        if (!s_lost)
        {
            s_lost = true;
            int error = Wl.wl_display_get_error(Display);
            Console.Error.WriteLine($"[cushtyui] the Wayland connection was lost (error {error})");
            Enqueue(new PlatformEvent { Kind = PlatformEventKind.Quit });
        }
    }
}
