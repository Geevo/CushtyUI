using System.Runtime.InteropServices;
using CushtyUI.Platform.Wayland;
using CushtyUI.Rendering;
using static CushtyUI.Platform.Linux.WaylandServer;

namespace CushtyUI.Platform.Linux;

/// <summary>
/// A Wayland compositor of the app's own, in the app, that the web engine's windows draw into: WebKitGTK is pointed
/// at it rather than at the desktop's, so each page's frames come here as dma-bufs (or shared memory) and are drawn
/// in the app's scene as any picture is. It serves one client, the engine's toolkit in this process, and only what
/// that asks of a compositor for an undecorated window, its popups and its cursor; it runs on a thread of its own,
/// as the toolkit waits on it. The same on a Wayland desktop and an X11 one: the desktop's compositor never sees it.
/// The engine's web processes reach it by its socket's name, which the toolkit's thread gives them as
/// WAYLAND_DISPLAY; they draw nothing there, but their toolkit needs a display to start.
/// </summary>
internal sealed unsafe partial class WebCompositor
{
    private static WebCompositor? s_running;

    private readonly nint _display, _loop;
    private readonly nint _client;
    private readonly int _wakeFd;
    private readonly Lock _postedLock = new();
    private readonly List<Posted> _posted = [];
    private readonly List<Posted> _running = [];
    private readonly Dictionary<nint, Surface> _surfaces = [];
    private readonly Dictionary<nint, Positioner> _positioners = [];
    private readonly List<nint> _outputs = [];
    private readonly List<WebSurface> _waiting = []; // pages whose toplevel hasn't been made yet
    private int _scale = 1;

    /// <summary>The descriptor the engine's toolkit connects with (its end of the socket pair).</summary>
    public int ClientFd { get; }

    /// <summary>Its socket's name in XDG_RUNTIME_DIR, for the engine's other processes; null with none.</summary>
    public string? SocketName { get; }

    /// <summary>The compositor, once started.</summary>
    public static WebCompositor? Running => s_running;

    /// <summary>Why the compositor couldn't start, or null.</summary>
    public static string? Failure { get; private set; }

    private WebCompositor(int serverFd, int clientFd)
    {
        ClientFd = clientFd;
        _display = wl_display_create();
        _loop = wl_display_get_event_loop(_display);
        wl_display_init_shm(_display);
        _wakeFd = Libc.eventfd(0, EfdCloexec | EfdNonblock);
        wl_event_loop_add_fd(_loop, _wakeFd, Readable, &OnWake, 0);
        var self = (nint)GCHandle.Alloc(this);
        Global(Interfaces.Compositor, 4, Kind.Compositor);
        Global(Interfaces.Subcompositor, 1, Kind.Subcompositor);
        Global(Interfaces.Output, 3, Kind.Output);
        Global(Interfaces.Seat, 5, Kind.Seat);
        Global(Interfaces.DataDeviceManager, 3, Kind.DataDeviceManager);
        Global(Interfaces.WmBase, 3, Kind.WmBase);
        Global(Interfaces.TextInputManager, 1, Kind.TextInputManager);
        if (Formats.Length > 0)
        {
            Global(Interfaces.Dmabuf, 4, Kind.Dmabuf); // without it the engine draws in shared memory
        }

        _client = wl_client_create(_display, serverFd);
        SocketName = Wl.Text(wl_display_add_socket_auto(_display));
        if (SocketName != null && Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { } runtime)
        {
            // It runs as long as the process does: its name goes as the process exits, as nothing is listening.
            string path = Path.Combine(runtime, SocketName);
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                File.Delete(path);
                File.Delete(path + ".lock");
            };
        }

        s_self = self;
    }

    private const int EfdCloexec = 0x80000, EfdNonblock = 0x800;
    private static nint s_self;

    private static WebCompositor Self => (WebCompositor)GCHandle.FromIntPtr(s_self).Target!;

    /// <summary>The compositor, started on its thread as the first page asks; null with why in
    /// <see cref="Failure"/> where libwayland-server isn't there.</summary>
    public static WebCompositor? Start()
    {
        if (s_running != null || Failure != null)
        {
            return s_running;
        }

        try
        {
            NativeLibrary.Load(Library);
        }
        catch (DllNotFoundException)
        {
            Failure = $"{Library} isn't installed (it comes with Wayland)";
            return null;
        }

        int* pair = stackalloc int[2];
        if (socketpair(AddressFamilyUnix, SockStream | SockCloexec, 0, pair) != 0)
        {
            Failure = "no socket pair for the web compositor";
            return null;
        }

        var compositor = new WebCompositor(pair[0], pair[1]);
        var thread = new Thread(compositor.Run) { IsBackground = true, Name = "CushtyUI web compositor" };
        thread.Start();
        s_running = compositor;
        return compositor;
    }

    private const int AddressFamilyUnix = 1, SockStream = 1, SockCloexec = 0x80000;

    [LibraryImport("libc")]
    private static partial int socketpair(int domain, int type, int protocol, int* fds);

    private void Global(WlInterface* wlInterface, int version, Kind kind) =>
        wl_global_create(_display, wlInterface, version, (nint)kind, &Bind);

    private void Run()
    {
        while (true)
        {
            wl_event_loop_dispatch(_loop, -1);
            RunPosted();
            wl_display_flush_clients(_display);
        }
    }

    // ---- Work from other threads -------------------------------------------

    private enum Work : byte
    {
        Release,
        FrameDone,
        Configure,
        Input,
        Run,
    }

    private readonly record struct Posted(Work Work, WebSurface? Page, HoleFrame? Frame, PageInput Input = default,
        Action? Run = null);

    private void Post(in Posted posted)
    {
        lock (_postedLock)
        {
            _posted.Add(posted);
        }

        ulong one = 1;
        Libc.write(_wakeFd, &one, 8);
    }

    /// <summary>Gives <paramref name="frame"/>'s buffer back to the engine to draw into again: the GPU is done with
    /// it.</summary>
    public void Release(HoleFrame frame) => Post(new Posted(Work.Release, null, frame));

    /// <summary>Tells <paramref name="page"/>'s window its frame was shown: it may draw the next.</summary>
    public void FrameShown(WebSurface page) => Post(new Posted(Work.FrameDone, page, null));

    /// <summary>Sizes <paramref name="page"/>'s window, as its element is.</summary>
    public void Resize(WebSurface page) => Post(new Posted(Work.Configure, page, null));

    [UnmanagedCallersOnly]
    private static int OnWake(int fd, uint mask, nint data)
    {
        ulong count;
        Libc.read(fd, &count, 8);
        return 0;
    }

    private void RunPosted()
    {
        lock (_postedLock)
        {
            _running.AddRange(_posted);
            _posted.Clear();
        }

        foreach (Posted posted in _running)
        {
            switch (posted.Work)
            {
                case Work.Release:
                    ReleaseNow(posted.Frame!);
                    break;
                case Work.FrameDone:
                    posted.Page!.Surface?.SendFrameDone(Environment.TickCount);
                    break;
                case Work.Configure:
                    Configure(posted.Page!);
                    break;
                case Work.Input:
                    Deliver(posted.Page!, posted.Input);
                    break;
                case Work.Run:
                    posted.Run!();
                    break;
            }
        }

        _running.Clear();
    }

    // ---- Pages ---------------------------------------------------------------

    /// <summary>
    /// Waits for the engine's window titled with <paramref name="page"/>'s token: the frames it draws go to the page
    /// from then on. On the toolkit's thread, before the window is shown.
    /// </summary>
    public void Expect(WebSurface page)
    {
        lock (_waiting)
        {
            _waiting.Add(page);
        }
    }

    private WebSurface? Claim(string title)
    {
        lock (_waiting)
        {
            for (int i = 0; i < _waiting.Count; i++)
            {
                if (_waiting[i].Token == title)
                {
                    WebSurface page = _waiting[i];
                    _waiting.RemoveAt(i);
                    return page;
                }
            }
        }

        return null;
    }

    private void Configure(WebSurface page)
    {
        if (page.Surface is not { Toplevel: not 0 } surface)
        {
            return;
        }

        (int width, int height, int scale) = page.Size;
        if (scale != _scale)
        {
            _scale = scale;
            foreach (nint output in _outputs)
            {
                SendOutput(output);
            }
        }

        var states = stackalloc uint[5] { 4, 5, 6, 7, 8 }; // activated, tiled on each side: no shadow, no rounding
        var array = new WlArray { Size = 5 * sizeof(uint), Alloc = 5 * sizeof(uint), Data = states };
        Post(surface.Toplevel, 0, [WlArgument.Of(width), WlArgument.Of(height), WlArgument.Of((nint)(&array))]);
        Post(surface.XdgSurface, 0, [WlArgument.Of(wl_display_next_serial(_display))]);
    }

    // ---- Binding and dispatch ------------------------------------------------

    private enum Kind
    {
        Compositor = 1,
        Surface,
        Region,
        Subcompositor,
        Subsurface,
        Seat,
        Pointer,
        Keyboard,
        Touch,
        Output,
        DataDeviceManager,
        DataDevice,
        DataSource,
        WmBase,
        Positioner,
        XdgSurface,
        Toplevel,
        Popup,
        Dmabuf,
        Params,
        Feedback,
        Buffer,
        Callback,
        TextInputManager,
        TextInput,
        DataOffer,
    }

    [UnmanagedCallersOnly]
    private static void Bind(nint client, nint data, uint version, uint id)
    {
        try
        {
            Self.Bound(client, (Kind)data, (int)version, id);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"CushtyUI web compositor: {error}");
        }
    }

    private void Bound(nint client, Kind kind, int version, uint id)
    {
        WlInterface* made = kind switch
        {
            Kind.Compositor => Interfaces.Compositor,
            Kind.Subcompositor => Interfaces.Subcompositor,
            Kind.Output => Interfaces.Output,
            Kind.Seat => Interfaces.Seat,
            Kind.DataDeviceManager => Interfaces.DataDeviceManager,
            Kind.WmBase => Interfaces.WmBase,
            Kind.TextInputManager => Interfaces.TextInputManager,
            _ => Interfaces.Dmabuf,
        };
        nint resource = Make(client, made, version, id, kind);
        switch (kind)
        {
            case Kind.Output:
                _outputs.Add(resource);
                SendOutput(resource);
                break;
            case Kind.Seat:
                const uint PointerAndKeyboard = 3;
                Post(resource, 0, [WlArgument.Of(PointerAndKeyboard)]);
                if (version >= 2)
                {
                    PostText(resource, 1, "seat0");
                }

                break;
            case Kind.Dmabuf when version < 4:
                SendFormats(resource);
                break;
        }
    }

    private void SendOutput(nint output)
    {
        fixed (byte* make = "CushtyUI\0"u8, model = "web\0"u8)
        {
            Post(output, 0,
                [
                    WlArgument.Of(0), WlArgument.Of(0), WlArgument.Of(0), WlArgument.Of(0), WlArgument.Of(0),
                    WlArgument.Of((nint)make), WlArgument.Of((nint)model), WlArgument.Of(0),
                ]);
        }

        Post(output, 1, [WlArgument.Of(3u), WlArgument.Of(1920), WlArgument.Of(1080), WlArgument.Of(60000)]);
        Post(output, 3, [WlArgument.Of(_scale)]);
        Post(output, 2);
    }

    private static nint Make(nint client, WlInterface* wlInterface, int version, uint id, Kind kind, nint data = 0)
    {
        nint resource = wl_resource_create(client, wlInterface, version, id);
        wl_resource_set_dispatcher(resource, &Dispatch, (nint)kind, data, &Destroyed);
        return resource;
    }

    private static nint MakeLike(nint parent, WlInterface* wlInterface, uint id, Kind kind, nint data = 0) =>
        Make(wl_resource_get_client(parent), wlInterface, wl_resource_get_version(parent), id, kind, data);

    [UnmanagedCallersOnly]
    private static int Dispatch(nint kind, nint resource, uint opcode, WlMessage* message, WlArgument* args)
    {
        try
        {
            Self.Request((Kind)kind, resource, opcode, args);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"CushtyUI web compositor: {error}");
        }

        return 0;
    }

    [UnmanagedCallersOnly]
    private static void Destroyed(nint resource)
    {
        try
        {
            Self.Gone(resource);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"CushtyUI web compositor: {error}");
        }
    }

    private void Request(Kind kind, nint resource, uint opcode, WlArgument* args)
    {
        switch (kind)
        {
            case Kind.Compositor:
                OnCompositor(resource, opcode, args);
                break;
            case Kind.Surface:
                _surfaces[resource].Request(this, opcode, args);
                break;
            case Kind.Subcompositor when opcode == 1:
                MakeLike(resource, Interfaces.Subsurface, args[0].Unsigned, Kind.Subsurface);
                break;
            case Kind.Seat:
                OnSeat(resource, opcode, args);
                break;
            case Kind.DataDeviceManager:
                OnDataDeviceManager(resource, opcode, args);
                break;
            case Kind.Pointer:
                OnPointer(resource, opcode, args);
                break;
            case Kind.TextInputManager:
                OnTextInputManager(resource, opcode, args);
                break;
            case Kind.TextInput:
                OnTextInput(resource, opcode, args);
                break;
            case Kind.DataOffer:
                OnDataOffer(resource, opcode, args);
                break;
            case Kind.DataSource:
                OnDataSource(resource, opcode, args);
                break;
            case Kind.DataDevice:
                OnDataDevice(resource, opcode, args);
                break;
            case Kind.WmBase:
                OnWmBase(resource, opcode, args);
                break;
            case Kind.Positioner:
                OnPositioner(resource, opcode, args);
                break;
            case Kind.XdgSurface:
                OnXdgSurface(resource, opcode, args);
                break;
            case Kind.Toplevel:
                OnToplevel(resource, opcode, args);
                break;
            case Kind.Popup:
                OnPopup(resource, opcode, args);
                break;
            case Kind.Dmabuf:
            case Kind.Params:
            case Kind.Buffer:
            case Kind.Feedback:
                OnDmabuf(kind, resource, opcode, args);
                break;
            default:
                if (IsDestroy(kind, opcode))
                {
                    wl_resource_destroy(resource); // the one request of theirs that matters here yet
                }

                break;
        }
    }

    // Each object's destroy request is opcode 0, or release for those listed.
    private static bool IsDestroy(Kind kind, uint opcode) => kind switch
    {
        Kind.Pointer => opcode == 1,
        Kind.Keyboard or Kind.Touch => opcode == 0,
        Kind.DataDevice => opcode == 2,
        Kind.DataSource => opcode == 1,
        _ => opcode == 0,
    };

    private void Gone(nint resource)
    {
        if (_surfaces.Remove(resource, out Surface? surface))
        {
            surface.Gone();
        }

        _positioners.Remove(resource);
        _outputs.Remove(resource);
        _pointers.Remove(resource);
        _keyboards.Remove(resource);
        _dataDevices.Remove(resource);
        _sources.Remove(resource);
        _clipboardOffers.Remove(resource);
        _textInputs.Remove(resource);
        if (_pointerOn?.Resource == resource)
        {
            _pointerOn = null;
        }

        if (_keyboardOn?.Resource == resource)
        {
            _keyboardOn = null;
        }

        if (_dropOn?.Resource == resource)
        {
            _dropOn = null;
        }

        GoneDmabuf(resource);
    }

    private void OnCompositor(nint resource, uint opcode, WlArgument* args)
    {
        if (opcode == 0)
        {
            nint made = MakeLike(resource, Interfaces.Surface, args[0].Unsigned, Kind.Surface);
            _surfaces[made] = new Surface(made);
        }
        else
        {
            MakeLike(resource, Interfaces.Region, args[0].Unsigned, Kind.Region);
        }
    }

    private void OnSeat(nint resource, uint opcode, WlArgument* args)
    {
        switch (opcode)
        {
            case 0:
                _pointers.Add(MakeLike(resource, Interfaces.Pointer, args[0].Unsigned, Kind.Pointer));
                break;
            case 1:
                nint keyboard = MakeLike(resource, Interfaces.Keyboard, args[0].Unsigned, Kind.Keyboard);
                _keyboards.Add(keyboard);
                SendKeymap(keyboard);
                break;
            case 2:
                MakeLike(resource, Interfaces.Touch, args[0].Unsigned, Kind.Touch);
                break;
            default:
                wl_resource_destroy(resource);
                break;
        }
    }

    private void OnDataDeviceManager(nint resource, uint opcode, WlArgument* args)
    {
        if (opcode == 0)
        {
            MakeLike(resource, Interfaces.DataSource, args[0].Unsigned, Kind.DataSource);
        }
        else
        {
            _dataDevices.Add(MakeLike(resource, Interfaces.DataDevice, args[0].Unsigned, Kind.DataDevice));
        }
    }

    private void OnWmBase(nint resource, uint opcode, WlArgument* args)
    {
        switch (opcode)
        {
            case 0:
                wl_resource_destroy(resource);
                break;
            case 1:
                nint positioner = MakeLike(resource, Interfaces.Positioner, args[0].Unsigned, Kind.Positioner);
                _positioners[positioner] = new Positioner();
                break;
            case 2:
                Surface surface = _surfaces[args[1].Pointer];
                surface.XdgSurface = MakeLike(resource, Interfaces.XdgSurface, args[0].Unsigned, Kind.XdgSurface,
                    args[1].Pointer);
                break;
        }
    }

    private void OnXdgSurface(nint resource, uint opcode, WlArgument* args)
    {
        Surface surface = _surfaces[wl_resource_get_user_data(resource)];
        switch (opcode)
        {
            case 0:
                wl_resource_destroy(resource);
                break;
            case 1:
                surface.Toplevel = MakeLike(resource, Interfaces.XdgToplevel, args[0].Unsigned, Kind.Toplevel,
                    surface.Resource);
                surface.Role = SurfaceRole.Toplevel;
                break;
            case 2:
                MakePopup(resource, surface, args);
                break;
            case 3:
                surface.Geometry = (args[0].Int, args[1].Int, args[2].Int, args[3].Int);
                break;
        }
    }

    private void OnToplevel(nint resource, uint opcode, WlArgument* args)
    {
        Surface surface = _surfaces[wl_resource_get_user_data(resource)];
        switch (opcode)
        {
            case 0:
                surface.Toplevel = 0;
                wl_resource_destroy(resource);
                break;
            case 2:
                string title = Wl.Text((byte*)args[0].Pointer) ?? "";
                if (surface.Page == null && Claim(title) is { } page)
                {
                    surface.Page = page;
                    page.Surface = surface;
                    foreach (nint output in _outputs)
                    {
                        if (SameClient(output, surface.Resource))
                        {
                            Post(surface.Resource, 0, [WlArgument.Of(output)]); // enter: the toolkit learns the scale
                        }
                    }

                    Configure(page);
                }

                break;
        }
    }

    private void MakePopup(nint xdgSurface, Surface surface, WlArgument* args)
    {
        surface.Role = SurfaceRole.Popup;
        surface.Popup = MakeLike(xdgSurface, Interfaces.XdgPopup, args[0].Unsigned, Kind.Popup, surface.Resource);
        if (args[1].Pointer != 0)
        {
            surface.Parent = _surfaces[wl_resource_get_user_data(args[1].Pointer)];
        }

        Place(surface, _positioners[args[2].Pointer]);
        Post(xdgSurface, 0, [WlArgument.Of(wl_display_next_serial(_display))]);
    }

    private void Place(Surface popup, Positioner place)
    {
        (Surface root, int parentX, int parentY) = popup.Parent?.InPage() ?? (popup, 0, 0);
        (int pageWidth, int pageHeight, _) = root.Page?.Size ?? (int.MaxValue, int.MaxValue, 1);
        (int x, int y, int width, int height) = place.Within(parentX, parentY, pageWidth, pageHeight);
        popup.PopupAt = (x, y);
        Post(popup.Popup, 0, [WlArgument.Of(x), WlArgument.Of(y), WlArgument.Of(width), WlArgument.Of(height)]);
    }

    private void OnPopup(nint resource, uint opcode, WlArgument* args)
    {
        Surface surface = _surfaces[wl_resource_get_user_data(resource)];
        if (opcode == 0)
        {
            Closed(surface);
            surface.Popup = 0;
            surface.Role = SurfaceRole.None;
            wl_resource_destroy(resource);
        }
        else if (opcode == 1) // grab: the keyboard goes to it, as the toolkit's menus read their keys there
        {
            surface.Grabbed = true;
            KeyboardTo(surface);
        }
        else if (opcode == 2)
        {
            Post(resource, 2, [args[1]]); // repositioned
            Place(surface, _positioners[args[0].Pointer]);
            Post(surface.XdgSurface, 0, [WlArgument.Of(wl_display_next_serial(_display))]);
        }
    }

    private void OnPositioner(nint resource, uint opcode, WlArgument* args)
    {
        Positioner place = _positioners[resource];
        switch (opcode)
        {
            case 0:
                wl_resource_destroy(resource);
                break;
            case 1:
                place.Width = args[0].Int;
                place.Height = args[1].Int;
                break;
            case 2:
                place.Anchor = (args[0].Int, args[1].Int, args[2].Int, args[3].Int);
                break;
            case 3:
                place.AnchorEdge = args[0].Unsigned;
                break;
            case 4:
                place.Gravity = args[0].Unsigned;
                break;
            case 6:
                place.Offset = (args[0].Int, args[1].Int);
                break;
        }
    }

    /// <summary>Where an xdg popup goes, from its positioner: its anchor point, the way it grows, its offset.</summary>
    internal sealed class Positioner
    {
        public int Width, Height;
        public (int X, int Y, int Width, int Height) Anchor;
        public uint AnchorEdge, Gravity;
        public (int X, int Y) Offset;

        /// <summary>
        /// Where it goes from its parent at (<paramref name="parentX"/>, <paramref name="parentY"/>) in a page of the
        /// size given, kept inside the page as a compositor keeps one on the screen: flipped to the other side of
        /// what it hangs from where it would run off and fits there, else slid along, and no bigger than the page.
        /// </summary>
        public (int X, int Y, int Width, int Height) Within(int parentX, int parentY, int pageWidth, int pageHeight)
        {
            int width = Math.Min(Width, Math.Max(1, pageWidth));
            int height = Math.Min(Height, Math.Max(1, pageHeight));
            (int x, int y) = Place(false, false);
            if (parentX + x + width > pageWidth || parentX + x < 0)
            {
                (int flippedX, _) = Place(true, false);
                x = parentX + flippedX >= 0 && parentX + flippedX + width <= pageWidth ? flippedX : x;
            }

            if (parentY + y + height > pageHeight || parentY + y < 0)
            {
                (_, int flippedY) = Place(false, true);
                y = parentY + flippedY >= 0 && parentY + flippedY + height <= pageHeight ? flippedY : y;
            }

            x = Math.Clamp(parentX + x, 0, Math.Max(0, pageWidth - width)) - parentX;
            y = Math.Clamp(parentY + y, 0, Math.Max(0, pageHeight - height)) - parentY;
            return (x, y, width, height);
        }

        // Where it goes, its anchor and gravity flipped on either axis.
        private (int X, int Y) Place(bool flipX, bool flipY)
        {
            (int fromX, int fromY) = Side(AnchorEdge);
            (int growX, int growY) = Side(Gravity);
            if (flipX)
            {
                (fromX, growX) = (-fromX, -growX);
            }

            if (flipY)
            {
                (fromY, growY) = (-fromY, -growY);
            }

            int x = Anchor.X + (Anchor.Width * (fromX + 1) / 2);
            int y = Anchor.Y + (Anchor.Height * (fromY + 1) / 2);
            x += (Width * (growX - 1) / 2) + (flipX ? -Offset.X : Offset.X); // a flip flips the offset too
            y += (Height * (growY - 1) / 2) + (flipY ? -Offset.Y : Offset.Y);
            return (x, y);
        }

        // An anchor or gravity as -1, 0 or 1 on each axis: none, top, bottom, left, right, then the corners.
        private static (int X, int Y) Side(uint edge) => edge switch
        {
            1 => (0, -1),
            2 => (0, 1),
            3 => (-1, 0),
            4 => (1, 0),
            5 => (-1, -1),
            6 => (-1, 1),
            7 => (1, -1),
            8 => (1, 1),
            _ => (0, 0),
        };
    }

    // Whether two objects are the same client's: one's events may name only its own objects.
    private static bool SameClient(nint one, nint other) =>
        wl_resource_get_client(one) == wl_resource_get_client(other);

    private static void Post(nint resource, uint opcode, ReadOnlySpan<WlArgument> args = default) =>
        WaylandServer.Post(resource, opcode, args);
}
