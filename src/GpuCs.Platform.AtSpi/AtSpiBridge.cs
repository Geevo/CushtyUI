using System.Runtime.InteropServices;
using GpuCs.UI;

namespace GpuCs.Platform.AtSpi;

/// <summary>
/// Exposes an app's semantic tree to Linux assistive technologies (Orca, accerciser, pyatspi) over AT-SPI 2:
/// a private connection to the accessibility bus, the app embedded under the desktop, and each element an
/// object at <c>/org/a11y/atspi/accessible/&lt;visual id&gt;</c> with the Accessible, Component, Action, Value,
/// Text and EditableText interfaces as its role calls for.
/// <para>
/// Threads: a watcher thread connects (so startup never waits on the bus) and then sleeps in <c>poll</c> on
/// the connection. When something arrives it calls <c>wake</c> and waits; the app thread answers everything in
/// <see cref="Pump"/>, reading the tree and acting on it with nothing shared. With no assistive technology
/// talking to the app, the bridge costs nothing per frame: <see cref="AfterCommit"/> returns at once unless a
/// client has registered for events, and the watcher stays asleep.
/// </para>
/// </summary>
public sealed unsafe partial class AtSpiBridge : IDisposable
{
    internal const string RootPath = "/org/a11y/atspi/accessible/root";
    internal const string NodePrefix = "/org/a11y/atspi/accessible/";
    internal const string NullPath = "/org/a11y/atspi/null";
    /// <summary>A link's AT-SPI Hyperlink, apart from its accessible (libatspi keeps one object per path).</summary>
    internal const string HyperlinkPrefix = "/org/a11y/atspi/hyperlink/";
    private const string RegistryBus = "org.a11y.atspi.Registry";

    private readonly ISemanticTree _tree;
    private readonly ISemanticActions? _actions;
    private readonly string _appName;
    private readonly Action _wake;
    private readonly bool _force, _trace;
    private readonly Thread? _watcher;
    private readonly DBusWriter _writer = new();
    private readonly DBusReader _reader = new();
    private GCHandle _self;

    private nint _connection;
    private string _desktopBus = RegistryBus, _desktopPath = RootPath;
    private int _wakeFd = -1;
    private volatile int _state; // Connecting, Ready, Stopped
    private volatile bool _pending;
    private readonly AutoResetEvent _drained = new(false);
    private const int Connecting = 0;
    private const int Ready = 1;
    private const int Stopped = 2;

    // Who listens for events (bus, event), from the registry. Only touched on the app thread once ready.
    private readonly List<(string Bus, string Event)> _listeners = [];
    private int _applicationId;
    // the frame last announced active (-1 none; MinValue: nothing announced)
    private int _activeFrameSent = int.MinValue;
    private readonly IWindowFrames? _frames;

    /// <summary>
    /// Starts connecting in the background and returns at once. Null if accessibility is turned off
    /// (<c>GPUCS_ACCESSIBILITY=0</c>) or this isn't Linux. <paramref name="wake"/> is called from another thread
    /// when the app thread should call <see cref="Pump"/>.
    /// </summary>
    /// <param name="frames">For an app with several windows (several roots in <paramref name="tree"/>): which is active
    /// and where each is. Null: one window, described by <see cref="WindowActive"/> and
    /// <see cref="WindowOrigin"/>.</param>
    public static AtSpiBridge? Start(
        ISemanticTree tree, ISemanticActions? actions, string appName, Action wake, bool windowActive = false,
        IWindowFrames? frames = null)
    {
        string? setting = Environment.GetEnvironmentVariable("GPUCS_ACCESSIBILITY");
        if (!OperatingSystem.IsLinux() || setting == "0")
        {
            return null;
        }

        return new AtSpiBridge(tree, actions, appName, wake, force: setting == "1", windowActive, frames);
    }

    private AtSpiBridge(
        ISemanticTree tree, ISemanticActions? actions, string appName, Action wake, bool force, bool windowActive,
        IWindowFrames? frames)
    {
        _frames = frames;
        _tree = tree;
        _actions = actions;
        _appName = appName;
        _wake = wake;
        _force = force;
        WindowActive = windowActive;
        _trace = Environment.GetEnvironmentVariable("GPUCS_ACCESSIBILITY_TRACE") == "1";
        _self = GCHandle.Alloc(this);
        _watcher = new Thread(Watch) { IsBackground = true, Name = "gpu-cs AT-SPI" };
        _watcher.Start();
    }

    /// <summary>True once the app is on the accessibility bus and embedded under the desktop.</summary>
    public bool Connected => _state == Ready;

    /// <summary>Why the bridge isn't connected, if it gave up (no bus, accessibility off, no libdbus).</summary>
    public string? Problem { get; private set; }

    /// <summary>The app's unique name on the accessibility bus ("" until connected).</summary>
    public string BusName { get; private set; } = "";

    /// <summary>
    /// True while some client (a screen reader) has registered for events: changes are then announced.
    /// </summary>
    public bool Listening { get; private set; }

    /// <summary>Events sent so far.</summary>
    public int EventsSent { get; private set; }

    /// <summary>Requests answered so far.</summary>
    public int RequestsHandled { get; private set; }

    /// <summary>
    /// Where the window's top-left is on screen (logical px), for screen coordinates; unknown (0, 0) on Wayland.
    /// </summary>
    public (int X, int Y) WindowOrigin { get; set; }

    /// <summary>The window has keyboard focus; set by the host on activation, announced to listeners.</summary>
    public bool WindowActive { get; set; }

    // Watcher thread --------------------------------------------------------------------------------

    private void Watch()
    {
        try
        {
            if (!Connect())
            {
                _state = Stopped;
                return;
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            Fail($"libdbus-1 is not available ({error.Message})");
            return;
        }
        catch (Exception error)
        {
            Fail(error.Message);
            return;
        }

        _state = Ready;
        int fd = 0;
        DBus.dbus_connection_get_unix_fd(_connection, &fd);
        // Messages that arrived while connecting are already queued: hand them over first.
        Signal();
        Libc.PollFd* fds = stackalloc Libc.PollFd[2];
        while (_state == Ready)
        {
            fds[0] = new Libc.PollFd { Fd = fd, Events = Libc.PollIn };
            fds[1] = new Libc.PollFd { Fd = _wakeFd, Events = Libc.PollIn };
            int ready = Libc.poll(fds, 2, -1);
            if (_state != Ready)
            {
                break;
            }

            if (ready < 0)
            {
                continue; // EINTR
            }

            if (fds[1].Revents != 0)
            {
                break; // Dispose
            }

            if ((fds[0].Revents & (Libc.PollErr | Libc.PollHup | Libc.PollNval)) != 0)
            {
                Problem = "the accessibility bus closed the connection";
                Signal(); // let the app thread see the disconnect and stop
                break;
            }

            Signal();
        }
    }

    // Hands the connection to the app thread and waits until it has read and answered everything.
    private void Signal()
    {
        _pending = true;
        _wake();
        while (_state == Ready && !_drained.WaitOne(1000))
        {
        }
    }

    private void Fail(string problem)
    {
        Problem = problem;
        _state = Stopped;
        if (_force || _trace)
        {
            Console.Error.WriteLine($"[gpu-cs] accessibility: {problem}");
        }
    }

    private bool Connect()
    {
        DBus.dbus_threads_init_default();
        DBus.Error dbusError;
        DBus.dbus_error_init(&dbusError);
        // As in libatspi: an explicit bus address wins over asking the session bus.
        string? address = Environment.GetEnvironmentVariable("AT_SPI_BUS_ADDRESS");
        if (string.IsNullOrEmpty(address) && !AskSessionBus(&dbusError, out address))
        {
            return false;
        }

        byte* addressText = DBus.Utf8(address!);
        _connection = DBus.dbus_connection_open_private(addressText, &dbusError);
        DBus.Free(addressText);
        if (_connection == 0)
        {
            Fail($"can't open the accessibility bus at {address}: {ErrorText(&dbusError)}");
            return false;
        }

        DBus.dbus_connection_set_exit_on_disconnect(_connection, 0);
        if (DBus.dbus_bus_register(_connection, &dbusError) == 0)
        {
            Fail("can't register on the accessibility bus: " + ErrorText(&dbusError));
            return false;
        }

        BusName = DBus.Str(DBus.dbus_bus_get_unique_name(_connection)) ?? "";
        _wakeFd = Libc.eventfd(0, 0x80000 /* EFD_CLOEXEC */);

        DBus.dbus_connection_add_filter(_connection, &Filter, GCHandle.ToIntPtr(_self), 0);
        AddMatch("type='signal',interface='org.a11y.atspi.Registry',member='EventListenerRegistered'");
        AddMatch("type='signal',interface='org.a11y.atspi.Registry',member='EventListenerDeregistered'");
        ReadRegisteredEvents();
        Embed();
        if (_trace)
        {
            Console.Error.WriteLine(
                $"[gpu-cs] accessibility: on {address} as {BusName}, {_listeners.Count} event listeners");
        }

        return true;
    }

    private static string ErrorText(DBus.Error* dbusError)
    {
        string text = DBus.dbus_error_is_set(dbusError) != 0
            ? $"{DBus.Str(dbusError->Name)}: {DBus.Str(dbusError->Message)}"
            : "unknown error";
        DBus.dbus_error_free(dbusError);
        return text;
    }

    private void AddMatch(string rule)
    {
        DBus.Error dbusError;
        DBus.dbus_error_init(&dbusError);
        byte* ruleText = DBus.Utf8(rule);
        DBus.dbus_bus_add_match(_connection, ruleText, &dbusError);
        DBus.Free(ruleText);
        if (DBus.dbus_error_is_set(&dbusError) != 0)
        {
            DBus.dbus_error_free(&dbusError);
        }
    }

    private static nint NewCall(string destination, string path, string interfaceName, string method)
    {
        byte* destinationText = DBus.Utf8(destination);
        byte* pathText = DBus.Utf8(path);
        byte* interfaceText = DBus.Utf8(interfaceName);
        byte* methodText = DBus.Utf8(method);
        nint message = DBus.dbus_message_new_method_call(destinationText, pathText, interfaceText, methodText);
        DBus.Free(destinationText);
        DBus.Free(pathText);
        DBus.Free(interfaceText);
        DBus.Free(methodText);
        return message;
    }

    // Blocking call; returns the reply (caller unrefs) or 0.
    private static nint CallBlocking(nint connection, nint message, out string? error)
    {
        DBus.Error dbusError;
        DBus.dbus_error_init(&dbusError);
        nint reply = DBus.dbus_connection_send_with_reply_and_block(connection, message, 3000, &dbusError);
        DBus.dbus_message_unref(message);
        error = reply == 0 ? ErrorText(&dbusError) : null;
        return reply;
    }

    private string? CallForString(nint connection, string destination, string path, string interfaceName, string method)
    {
        nint reply = CallBlocking(connection, NewCall(destination, path, interfaceName, method), out _);
        if (reply == 0)
        {
            return null;
        }

        try
        {
            _reader.Begin(reply);
            return _reader.Type == DBus.TypeString ? _reader.String() : null;
        }
        finally
        {
            DBus.dbus_message_unref(reply);
        }
    }

    private bool AskSessionBus(DBus.Error* dbusError, out string? address)
    {
        address = null;
        nint session = DBus.dbus_bus_get_private(DBus.BusSession, dbusError);
        if (session == 0)
        {
            Fail("no session bus: " + ErrorText(dbusError));
            return false;
        }

        DBus.dbus_connection_set_exit_on_disconnect(session, 0);
        try
        {
            // Toolkits connect only while accessibility is on (it is whenever an AT has asked for it).
            if (!_force && !StatusEnabled(session))
            {
                Fail("accessibility is off (org.a11y.Status); GPUCS_ACCESSIBILITY=1 forces it");
                return false;
            }

            address = CallForString(session, "org.a11y.Bus", "/org/a11y/bus", "org.a11y.Bus", "GetAddress");
        }
        finally
        {
            DBus.dbus_connection_close(session);
            DBus.dbus_connection_unref(session);
        }

        if (string.IsNullOrEmpty(address))
        {
            Fail("no accessibility bus (org.a11y.Bus.GetAddress failed)");
            return false;
        }

        return true;
    }

    private bool StatusEnabled(nint session)
    {
        bool enabled = false;
        foreach (string property in (ReadOnlySpan<string>)["IsEnabled", "ScreenReaderEnabled"])
        {
            nint message = NewCall("org.a11y.Bus", "/org/a11y/bus", "org.freedesktop.DBus.Properties", "Get");
            _writer.Begin(message);
            _writer.String("org.a11y.Status");
            _writer.String(property);
            nint reply = CallBlocking(session, message, out _);
            if (reply == 0)
            {
                return true; // no status to go by: connect anyway
            }

            try
            {
                _reader.Begin(reply);
                _reader.Enter();
                if (_reader.Type == DBus.TypeBoolean && _reader.Bool())
                {
                    enabled = true;
                }
            }
            finally
            {
                DBus.dbus_message_unref(reply);
            }
        }

        return enabled;
    }

    private void ReadRegisteredEvents()
    {
        nint call = NewCall(RegistryBus, "/org/a11y/atspi/registry", "org.a11y.atspi.Registry", "GetRegisteredEvents");
        nint reply = CallBlocking(_connection, call, out _);
        if (reply == 0)
        {
            return;
        }

        try
        {
            _reader.Begin(reply);
            if (_reader.Type != DBus.TypeArray)
            {
                return;
            }

            _reader.Enter();
            while (_reader.Type == DBus.TypeStruct)
            {
                _reader.Enter();
                string bus = _reader.String(), ev = _reader.String();
                _reader.Leave();
                _listeners.Add((bus, ev));
            }
        }
        finally
        {
            DBus.dbus_message_unref(reply);
        }

        Listening = _listeners.Count > 0;
    }

    private void Embed()
    {
        nint message = NewCall(RegistryBus, RootPath, "org.a11y.atspi.Socket", "Embed");
        _writer.Begin(message);
        _writer.Reference(BusName, RootPath);
        nint reply = CallBlocking(_connection, message, out string? error);
        if (reply == 0)
        {
            throw new InvalidOperationException("the registry refused to embed the app: " + error);
        }

        try
        {
            _reader.Begin(reply);
            if (_reader.Type == DBus.TypeStruct)
            {
                _reader.Enter();
                _desktopBus = _reader.String();
                _desktopPath = _reader.String();
                _reader.Leave();
            }
        }
        finally
        {
            DBus.dbus_message_unref(reply);
        }
    }

    // App thread ------------------------------------------------------------------------------------

    /// <summary>
    /// Answers whatever clients sent since the last call. Call on the app thread after each batch of events
    /// (before the app re-renders); returns at once when nothing arrived.
    /// </summary>
    public void Pump()
    {
        if (!_pending)
        {
            return;
        }

        _pending = false;
        try
        {
            if (_state == Ready)
            {
                DBus.dbus_connection_read_write(_connection, 0);
                while (DBus.dbus_connection_dispatch(_connection) == DBus.DispatchDataRemains)
                {
                }

                DBus.dbus_connection_flush(_connection);
                if (DBus.dbus_connection_get_is_connected(_connection) == 0)
                {
                    Problem ??= "the accessibility bus closed the connection";
                    _state = Stopped;
                }
            }
        }
        finally
        {
            _view = null; // the next request reads the tree afresh
            _drained.Set();
        }
    }

    /// <summary>
    /// Announces what changed (focus, checked, names, values, text, caret, elements added and removed) to the
    /// clients listening. Call on the app thread after each commit. Returns at once when nobody listens or
    /// nothing changed.
    /// </summary>
    public void AfterCommit()
    {
        if (!Listening || _state != Ready)
        {
            return;
        }

        if (ActiveFrameNow != _activeFrameSent)
        {
            AnnounceActive();
        }

        long version = _tree.SemanticVersion;
        if (version == _publishedVersion && _published != null)
        {
            return;
        }

        _publishedVersion = version;
        View now = BuildView();
        if (_published != null)
        {
            Announce(_published, now);
        }

        _published = now;
        DBus.dbus_connection_flush(_connection);
    }

    [UnmanagedCallersOnly]
    private static int Filter(nint connection, nint message, nint userData)
    {
        // Native callback: nothing may escape.
        try
        {
            return ((AtSpiBridge)GCHandle.FromIntPtr(userData).Target!).OnMessage(message);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"[gpu-cs] accessibility: {error}");
            return DBus.HandlerNotYetHandled;
        }
    }

    public void Dispose()
    {
        _state = Stopped;
        _drained.Set();
        if (_wakeFd >= 0)
        {
            ulong one = 1;
            Libc.write(_wakeFd, &one, 8);
        }

        if (_watcher != null && !_watcher.Join(TimeSpan.FromSeconds(4)))
        {
            return; // stuck connecting: leave it be
        }

        if (_connection != 0)
        {
            DBus.dbus_connection_close(_connection);
            DBus.dbus_connection_unref(_connection);
            _connection = 0;
        }

        if (_wakeFd >= 0)
        {
            Libc.close(_wakeFd);
        }

        _wakeFd = -1;
        _writer.Dispose();
        _reader.Dispose();
        if (_self.IsAllocated)
        {
            _self.Free();
        }
    }
}
