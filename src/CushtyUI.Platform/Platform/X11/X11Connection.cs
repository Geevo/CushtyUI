using System.Diagnostics;
using System.Globalization;
using System.Text;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.X11;

/// <summary>
/// The app's one connection to the X server, on the main thread: the screen, its visuals and whether a compositor
/// runs, the display scale (Xft.dpi), the monitors (RandR), and the wait for events. Each event is handed to the
/// window or the input it's for; what it means is queued as <see cref="PlatformEvent"/>s.
/// </summary>
internal static unsafe partial class X11Connection
{
    public static nint Connection { get; private set; }
    public static uint Root { get; private set; }
    public static uint RootVisual { get; private set; }
    public static byte RootDepth { get; private set; }

    /// <summary>A 32-bit visual with alpha (0 for none): a window in it can be see-through where a compositor runs.
    /// </summary>
    public static uint ArgbVisual { get; private set; }

    private static int s_screenNumber;
    private static nint s_screen;
    private static int s_fd = -1, s_wakeFd = -1;
    private static bool s_tried, s_lost;
    private static uint s_compositorAtom;
    private static HashSet<uint> s_supported = [];

    public static readonly Queue<PlatformEvent> Pending = new();
    private static readonly Dictionary<uint, X11Window> Windows = [];

    /// <summary>The scale Xft.dpi gives (its dots per inch over 96), 1 where it isn't set.</summary>
    public static float Scale { get; private set; } = 1;

    /// <summary>The server's last time an event carried: what selections and window manager requests are dated by.
    /// </summary>
    public static uint LastTime;

    /// <summary>Connects once; false where there's no X server (DISPLAY) or no libxcb.</summary>
    public static bool Connect()
    {
        if (s_tried)
        {
            return Connection != 0;
        }

        s_tried = true;
        try
        {
            int screen;
            nint connection = Xcb.xcb_connect(null, &screen);
            if (Xcb.xcb_connection_has_error(connection) != 0)
            {
                Xcb.xcb_disconnect(connection);
                return false;
            }

            Connection = connection;
            s_screenNumber = screen;
        }
        catch (DllNotFoundException)
        {
            return false;
        }

        Xcb.LoadOptional();
        FindScreen();
        X11Atoms.Intern(Connection);
        s_compositorAtom = X11Atoms.InternAll(Connection, [$"_NET_WM_CM_S{s_screenNumber}"])[0];
        s_supported = [.. ReadAtoms(Root, X11Atoms.NetSupported)];
        Scale = ReadScale();
        uint rootEvents = PropertyChangeMask;
        Xcb.xcb_change_window_attributes(Connection, Root, EventMaskAttribute, &rootEvents); // Xft.dpi changing
        ReadMonitors();
        SetUpInput();
        s_fd = Xcb.xcb_get_file_descriptor(Connection);
        const int NonBlockingCloseOnExec = 0x800 | 0x80000; // EFD_NONBLOCK | EFD_CLOEXEC
        s_wakeFd = Libc.eventfd(0, NonBlockingCloseOnExec);
        Xcb.xcb_flush(Connection);
        return true;
    }

    public const uint EventMaskAttribute = 0x800, PropertyChangeMask = 0x400000;

    // The screen the connection names (DISPLAY's ".n"), its root window, and its 32-bit visual if it has one.
    private static void FindScreen()
    {
        ScreenIterator screens = Xcb.xcb_setup_roots_iterator(Xcb.xcb_get_setup(Connection));
        byte* screen = screens.Data;
        for (int index = 0; index < s_screenNumber && screen != null; index++)
        {
            screen = NextScreen(screen);
        }

        s_screen = (nint)screen;
        const int RootField = 0, RootVisualField = 32, RootDepthField = 38;
        Root = Xcb.U32(screen, RootField);
        RootVisual = Xcb.U32(screen, RootVisualField);
        RootDepth = screen[RootDepthField];
        ArgbVisual = FindArgbVisual(screen);
    }

    // xcb_screen_t is 40 bytes, then its depths, each 8 bytes and 24 for each of its visuals.
    private const int ScreenSize = 40, DepthSize = 8, VisualSize = 24;

    private static byte* NextScreen(byte* screen)
    {
        const int DepthCountField = 39;
        byte* depth = screen + ScreenSize;
        for (int i = 0; i < screen[DepthCountField]; i++)
        {
            depth += DepthSize + (Xcb.U16(depth, 2) * VisualSize);
        }

        return depth;
    }

    private static uint FindArgbVisual(byte* screen)
    {
        const int DepthCountField = 39, TrueColor = 4;
        byte* depth = screen + ScreenSize;
        for (int i = 0; i < screen[DepthCountField]; i++)
        {
            int visuals = Xcb.U16(depth, 2);
            if (depth[0] == 32)
            {
                for (int j = 0; j < visuals; j++)
                {
                    byte* visual = depth + DepthSize + (j * VisualSize);
                    if (visual[4] == TrueColor)
                    {
                        return Xcb.U32(visual, 0);
                    }
                }
            }

            depth += DepthSize + (visuals * VisualSize);
        }

        return 0;
    }

    /// <summary>Whether a compositor runs (owns _NET_WM_CM_Sn): only then does a window's alpha show through.
    /// </summary>
    public static bool Compositing
    {
        get
        {
            uint cookie = Xcb.xcb_get_selection_owner(Connection, s_compositorAtom);
            byte* reply = Xcb.xcb_get_selection_owner_reply(Connection, cookie, null);
            if (reply == null)
            {
                return false;
            }

            const int OwnerField = 8;
            bool owned = Xcb.U32(reply, OwnerField) != 0;
            Libc.free(reply);
            return owned;
        }
    }

    /// <summary>Whether the window manager says it does this (an atom in _NET_SUPPORTED).</summary>
    public static bool Supports(uint atom) => s_supported.Contains(atom);

    // Xft.dpi, from the resources the desktop puts on the root window.
    private static float ReadScale() => ScaleFromResources(ReadText(Root, X11Atoms.ResourceManager, X11Atoms.String));

    /// <summary>
    /// The scale the resources' Xft.dpi gives, its dots per inch over 96, to the nearest 1/120 as Wayland's fractional
    /// scales are; 1 where it isn't set or can't be read.
    /// </summary>
    public static float ScaleFromResources(string resources)
    {
        foreach (string line in resources.Split('\n'))
        {
            if (!line.StartsWith("Xft.dpi:", StringComparison.Ordinal))
            {
                continue;
            }

            string value = line["Xft.dpi:".Length..].Trim();
            bool read = float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float dpi);
            if (read && dpi > 0)
            {
                return MathF.Round(dpi / 96f * 120f) / 120f;
            }
        }

        return 1;
    }

    // Monitors --------------------------------------------------------------------------------------------------

    /// <summary>A monitor's place on the screen and the part of it the panels leave, physical px.</summary>
    public readonly record struct MonitorArea(
        int X, int Y, int Width, int Height, int WorkX, int WorkY, int WorkWidth, int WorkHeight);

    private readonly record struct Monitor(uint Id, string Name, int X, int Y, int Width, int Height, float Refresh);

    private static Monitor[] s_monitors = [];

    // The enabled CRTCs, each a monitor: where it is, its output's name and its mode's refresh rate.
    private static void ReadMonitors()
    {
        if (Xcb.RandrResources == null)
        {
            return;
        }

        byte* resources = Xcb.RandrResourcesReply(Connection, Xcb.RandrResources(Connection, Root), null);
        if (resources == null)
        {
            return;
        }

        const int CrtcCountField = 16, OutputCountField = 18, ModeCountField = 20, ConfigTimeField = 12;
        const int DataStart = 32, ModeSize = 32;
        int crtcCount = Xcb.U16(resources, CrtcCountField), outputCount = Xcb.U16(resources, OutputCountField);
        int modeCount = Xcb.U16(resources, ModeCountField);
        uint configTime = Xcb.U32(resources, ConfigTimeField);
        byte* modes = resources + DataStart + (4 * (crtcCount + outputCount));
        var monitors = new List<Monitor>();
        for (int i = 0; i < crtcCount; i++)
        {
            uint crtc = Xcb.U32(resources, DataStart + (4 * i));
            byte* info = Xcb.RandrCrtcInfoReply(Connection, Xcb.RandrCrtcInfo(Connection, crtc, configTime), null);
            if (info == null)
            {
                continue;
            }

            const int XField = 12, YField = 14, WidthField = 16, HeightField = 18, ModeField = 20;
            const int OutputCountInCrtc = 28, OutputsStart = 32;
            uint mode = Xcb.U32(info, ModeField);
            if (mode != 0 && Xcb.U16(info, OutputCountInCrtc) > 0)
            {
                string name = OutputName(Xcb.U32(info, OutputsStart), configTime);
                float refresh = RefreshOf(modes, modeCount, ModeSize, mode);
                monitors.Add(new Monitor(
                    crtc, name, Xcb.I16(info, XField), Xcb.I16(info, YField), Xcb.U16(info, WidthField),
                    Xcb.U16(info, HeightField), refresh));
            }

            Libc.free(info);
        }

        Libc.free(resources);
        s_monitors = [.. monitors];
    }

    private static string OutputName(uint output, uint configTime)
    {
        byte* info = Xcb.RandrOutputInfoReply(Connection, Xcb.RandrOutputInfo(Connection, output, configTime), null);
        if (info == null)
        {
            return "?";
        }

        const int CrtcCount = 26, ModeCount = 28, CloneCount = 32, NameLength = 34, ListsStart = 36;
        int lists = Xcb.U16(info, CrtcCount) + Xcb.U16(info, ModeCount) + Xcb.U16(info, CloneCount);
        string name = Encoding.UTF8.GetString(info + ListsStart + (4 * lists), Xcb.U16(info, NameLength));
        Libc.free(info);
        return name;
    }

    // A mode's refresh rate: its dot clock over its total pixels a frame.
    private static float RefreshOf(byte* modes, int count, int size, uint id)
    {
        const int DotClockField = 8, HorizontalTotalField = 16, VerticalTotalField = 24;
        for (int i = 0; i < count; i++)
        {
            byte* mode = modes + (i * size);
            if (Xcb.U32(mode, 0) != id)
            {
                continue;
            }

            double pixels = (double)Xcb.U16(mode, HorizontalTotalField) * Xcb.U16(mode, VerticalTotalField);
            return pixels > 0 ? (float)(Xcb.U32(mode, DotClockField) / pixels) : 0;
        }

        return 0;
    }

    /// <summary>
    /// Where the monitor a point of the screen is on is (the first where none is), physical px, and the part of it
    /// the desktop's panels leave (_NET_WORKAREA, the whole desktop's, cut to the monitor): empty where RandR says
    /// nothing.
    /// </summary>
    public static MonitorArea MonitorBoundsAt(int x, int y)
    {
        Monitor found = s_monitors.Length > 0 ? s_monitors[0] : default;
        foreach (Monitor monitor in s_monitors)
        {
            if (x >= monitor.X && y >= monitor.Y && x < monitor.X + monitor.Width && y < monitor.Y + monitor.Height)
            {
                found = monitor;
                break;
            }
        }

        (int workX, int workY, int workRight, int workBottom) =
            (found.X, found.Y, found.X + found.Width, found.Y + found.Height);
        byte[] area = ReadProperty(Root, X11Atoms.NetWorkarea, X11Atoms.Cardinal);
        if (area.Length >= 16)
        {
            ReadOnlySpan<int> work = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(area);
            workX = Math.Max(workX, work[0]);
            workY = Math.Max(workY, work[1]);
            workRight = Math.Min(workRight, work[0] + work[2]);
            workBottom = Math.Min(workBottom, work[1] + work[3]);
        }

        return new MonitorArea(found.X, found.Y, found.Width, found.Height, workX, workY,
            Math.Max(0, workRight - workX), Math.Max(0, workBottom - workY));
    }

    /// <summary>Where the pointer is on the screen, physical px; null where the server doesn't say.</summary>
    public static (int X, int Y)? PointerOnScreen()
    {
        byte* reply = Xcb.xcb_query_pointer_reply(Connection, Xcb.xcb_query_pointer(Connection, Root), null);
        if (reply == null)
        {
            return null;
        }

        const int RootXField = 16, RootYField = 18;
        (int X, int Y) at = (Xcb.I16(reply, RootXField), Xcb.I16(reply, RootYField));
        Libc.free(reply);
        return at;
    }

    /// <summary>The monitor a point of the screen is on (the first where none is), as id, name and refresh rate.
    /// </summary>
    public static (uint Id, string Name, float RefreshRate) MonitorAt(int x, int y)
    {
        foreach (Monitor monitor in s_monitors)
        {
            bool inside = x >= monitor.X && y >= monitor.Y && x < monitor.X + monitor.Width
                && y < monitor.Y + monitor.Height;
            if (inside)
            {
                return (monitor.Id, monitor.Name, monitor.Refresh);
            }
        }

        return s_monitors.Length > 0 ? (s_monitors[0].Id, s_monitors[0].Name, s_monitors[0].Refresh) : (0, "X11", 0);
    }

    // Properties ------------------------------------------------------------------------------------------------

    /// <summary>A property's value as bytes, empty where the window has none.</summary>
    public static byte[] ReadProperty(uint window, uint property, uint type, bool delete = false)
    {
        const uint Longs = 1 << 22; // 16 MiB at most
        uint cookie = Xcb.xcb_get_property(Connection, delete ? (byte)1 : (byte)0, window, property, type, 0, Longs);
        byte* reply = Xcb.xcb_get_property_reply(Connection, cookie, null);
        if (reply == null)
        {
            return [];
        }

        int length = Xcb.xcb_get_property_value_length(reply);
        byte[] value = new ReadOnlySpan<byte>(Xcb.xcb_get_property_value(reply), length).ToArray();
        Libc.free(reply);
        return value;
    }

    public static string ReadText(uint window, uint property, uint type) =>
        Encoding.UTF8.GetString(ReadProperty(window, property, type));

    public static uint[] ReadAtoms(uint window, uint property)
    {
        byte[] value = ReadProperty(window, property, X11Atoms.Atom);
        var atoms = new uint[value.Length / 4];
        Buffer.BlockCopy(value, 0, atoms, 0, atoms.Length * 4);
        return atoms;
    }

    /// <summary>Sets a property of 32-bit values (atoms, cardinals, windows).</summary>
    public static void SetProperty(uint window, uint property, uint type, ReadOnlySpan<uint> values)
    {
        const byte Replace = 0, Format32 = 32;
        fixed (uint* data = values)
        {
            Xcb.xcb_change_property(Connection, Replace, window, property, type, Format32, (uint)values.Length, data);
        }
    }

    public static void SetText(uint window, uint property, uint type, string text)
    {
        const byte Replace = 0, Format8 = 8;
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        fixed (byte* data = bytes)
        {
            Xcb.xcb_change_property(Connection, Replace, window, property, type, Format8, (uint)bytes.Length, data);
        }
    }

    /// <summary>
    /// A client message to the window manager about a window (_NET_WM_STATE, _NET_ACTIVE_WINDOW and the rest), sent
    /// to the root window as EWMH asks.
    /// </summary>
    public static void SendToWindowManager(uint window, uint type, uint data0, uint data1 = 0, uint data2 = 0,
        uint data3 = 0, uint data4 = 0)
    {
        const byte ClientMessage = 33, Format32 = 32;
        const uint SubstructureNotifyRedirect = 0x80000 | 0x100000;
        byte* message = stackalloc byte[32];
        new Span<byte>(message, 32).Clear();
        message[0] = ClientMessage;
        message[1] = Format32;
        *(uint*)(message + 4) = window;
        *(uint*)(message + 8) = type;
        var data = (uint*)(message + 12);
        (data[0], data[1], data[2], data[3], data[4]) = (data0, data1, data2, data3, data4);
        Xcb.xcb_send_event(Connection, 0, Root, SubstructureNotifyRedirect, message);
        Xcb.xcb_flush(Connection);
    }

    // Windows ---------------------------------------------------------------------------------------------------

    public static void AddWindow(X11Window window) => Windows[window.Handle] = window;

    public static void RemoveWindow(X11Window window)
    {
        Windows.Remove(window.Handle);
        ForgetFocus(window);
        if (Windows.Count == 0)
        {
            Pending.Clear();
        }
    }

    public static X11Window? ByHandle(uint handle) =>
        Windows.TryGetValue(handle, out X11Window? window) ? window : null;

    public static void Enqueue(in PlatformEvent platformEvent) => Pending.Enqueue(platformEvent);

    // The wait ----------------------------------------------------------------------------------------------------

    /// <summary>Wakes the wait from any thread; what for is in each window's flags.</summary>
    public static void WakeFromAnyThread()
    {
        ulong one = 1;
        Libc.write(s_wakeFd, &one, sizeof(ulong));
    }

    private static readonly long TicksPerMs = Stopwatch.Frequency / 1000;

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
            if (now >= deadline)
            {
                return false;
            }

            int wait = deadline == long.MaxValue
                ? -1
                : Math.Max(0, (int)Math.Ceiling((deadline - now) / (double)TicksPerMs));
            WaitForInput(wait);
        }
    }

    // Sleeps until the server sends something, a wake comes, or the time is up.
    private static void WaitForInput(int timeoutMs)
    {
        if (Connection == 0)
        {
            Thread.Sleep(timeoutMs < 0 ? 100 : timeoutMs);
            return;
        }

        PollFd* fds = stackalloc PollFd[2];
        fds[0] = new PollFd { Fd = s_fd, Events = Libc.PollIn };
        fds[1] = new PollFd { Fd = s_wakeFd, Events = Libc.PollIn };
        Libc.poll(fds, 2, timeoutMs);
        if ((fds[1].Revents & Libc.PollIn) != 0)
        {
            ulong count;
            Libc.read(s_wakeFd, &count, sizeof(ulong));
        }
    }

    /// <summary>Handles what the server has sent, waiting up to <paramref name="timeoutMs"/> for some first.</summary>
    public static void Pump(int timeoutMs)
    {
        Drain();
        WaitForInput(timeoutMs);
        Drain();
    }

    /// <summary>The left button's press was handed to the window manager: no release will come.</summary>
    public static void EndPress() => LeftHeld = false;

    /// <summary>The next pending event of any window, if there is one, without waiting.</summary>
    public static bool PollAny(out PlatformEvent platformEvent)
    {
        if (Pending.Count == 0 && Connection != 0)
        {
            Drain();
        }

        return Pending.TryDequeue(out platformEvent);
    }

    // Handles every event the server has sent, and the wakes.
    private static void Drain()
    {
        Xcb.xcb_flush(Connection);
        byte* xEvent;
        while ((xEvent = NextEvent()) != null)
        {
            try
            {
                Handle(xEvent);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("[cushtyui] x11 event: " + error);
            }
            finally
            {
                Libc.free(xEvent);
            }
        }

        if (Xcb.xcb_connection_has_error(Connection) != 0)
        {
            Lost();
        }

        foreach (X11Window window in Windows.Values)
        {
            window.TakeWakes();
        }
    }

    // One event looked at ahead (a key's release, to see whether a press of the same key at the same time follows:
    // the server's key repeat), handed out before the next is read.
    private static byte* s_lookahead;

    private static byte* NextEvent()
    {
        byte* xEvent = s_lookahead;
        if (xEvent != null)
        {
            s_lookahead = null;
            return xEvent;
        }

        return Xcb.xcb_poll_for_event(Connection);
    }

    /// <summary>X11's event codes (the response type, its top bit saying the event was sent by a client).</summary>
    public const int KeyPress = 2, KeyRelease = 3, ButtonPress = 4, ButtonRelease = 5, MotionNotify = 6;
    public const int EnterNotify = 7, LeaveNotify = 8, FocusIn = 9, FocusOut = 10, Expose = 12, UnmapNotify = 18;
    public const int MapNotify = 19, ConfigureNotify = 22, PropertyNotify = 28, SelectionClear = 29;
    public const int SelectionRequest = 30, SelectionNotify = 31, ClientMessage = 33, MappingNotify = 34;
    public const int GenericEvent = 35;

    internal static void Handle(byte* xEvent)
    {
        int type = xEvent[0] & 0x7F;
        switch (type)
        {
            case 0:
                OnError(xEvent);
                break;
            case KeyPress:
            case KeyRelease:
                OnKey(xEvent, type == KeyPress);
                break;
            case ButtonPress:
            case ButtonRelease:
                OnButton(xEvent, type == ButtonPress);
                break;
            case MotionNotify:
                OnMotion(xEvent);
                break;
            case EnterNotify:
            case LeaveNotify:
                OnCrossing(xEvent, type == EnterNotify);
                break;
            case FocusIn:
            case FocusOut:
                OnFocus(xEvent, type == FocusIn);
                break;
            case SelectionClear:
                OnSelectionClear(xEvent);
                break;
            case SelectionRequest:
                OnSelectionRequest(xEvent);
                break;
            case SelectionNotify:
                break; // a selection's answer comes while its read waits for it (ReadSelection); a late one is dropped
            case MappingNotify:
                ReadKeymap();
                break;
            case GenericEvent:
                OnGeneric(xEvent);
                break;
            case var xkb when xkb == s_xkbEvent && s_xkbEvent != 0:
                // NewKeyboardNotify (0) or MapNotify (1), at 1: a layout switched or a keyboard plugged in.
                ReadKeymap();
                break;
            case PropertyNotify when Xcb.U32(xEvent, 4) == Root:
                OnRootProperty(Xcb.U32(xEvent, 8));
                break;
            default:
                // The rest is a window's own: Expose, Map, Unmap, Configure, Property and ClientMessage name it at 4,
                // Configure, Map and Unmap their window again at 8 (the same here: only structure of our own).
                if (ByHandle(Xcb.U32(xEvent, 4)) is { } window)
                {
                    window.OnEvent(type, xEvent);
                }

                break;
        }
    }

    internal static readonly bool Tracing = Environment.GetEnvironmentVariable("CUSHTY_TRACE_X11") == "1";

    /// <summary>Says what came from the server, with CUSHTY_TRACE_X11=1.</summary>
    internal static void Trace(string what)
    {
        if (Tracing)
        {
            Console.Error.WriteLine("[cushtyui] x11: " + what);
        }
    }

    private static void OnError(byte* xEvent)
    {
        if (Tracing)
        {
            const int CodeField = 1, MajorField = 10;
            Console.Error.WriteLine($"[cushtyui] X11 error {xEvent[CodeField]} from request {xEvent[MajorField]}");
        }
    }

    private static void OnRootProperty(uint atom)
    {
        if (atom != X11Atoms.ResourceManager)
        {
            return;
        }

        float scale = ReadScale();
        if (scale != Scale)
        {
            Scale = scale;
            foreach (X11Window window in Windows.Values)
            {
                window.ScaleChanged();
            }
        }
    }

    // The X server went away: the app can only quit.
    private static void Lost()
    {
        if (!s_lost)
        {
            s_lost = true;
            Console.Error.WriteLine("[cushtyui] the X11 connection was lost");
            Enqueue(new PlatformEvent { Kind = PlatformEventKind.Quit });
        }
    }

    /// <summary>The screen's cursor context for the theme's cursors, made once.</summary>
    public static nint Screen => s_screen;
}
