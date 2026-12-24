using CushtyUI.DesktopBus;

namespace CushtyUI.Platform.AtSpi;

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
internal sealed unsafe partial class AtSpiBridge : IDisposable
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
    private DBusConnection? _connection;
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
    /// (<c>CUSHTY_ACCESSIBILITY=0</c>) or this isn't Linux. <paramref name="wake"/> is called from another thread
    /// when the app thread should call <see cref="Pump"/>.
    /// </summary>
    /// <param name="frames">For an app with several windows (several roots in <paramref name="tree"/>): which is active
    /// and where each is. Null: one window, described by <see cref="WindowActive"/> and
    /// <see cref="WindowOrigin"/>.</param>
    public static AtSpiBridge? Start(
        ISemanticTree tree, ISemanticActions? actions, string appName, Action wake, bool windowActive = false,
        IWindowFrames? frames = null)
    {
        string? setting = Environment.GetEnvironmentVariable("CUSHTY_ACCESSIBILITY");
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
        _trace = Environment.GetEnvironmentVariable("CUSHTY_ACCESSIBILITY_TRACE") == "1";
        _watcher = new Thread(Watch) { IsBackground = true, Name = "CushtyUI AT-SPI" };
        _watcher.Start();
    }

    /// <summary>True once the app is on the accessibility bus and embedded under the desktop.</summary>
    public bool Connected => _state == Ready;

    /// <summary>Why the bridge isn't connected, if it gave up (no bus, accessibility off).</summary>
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
        catch (Exception error)
        {
            Fail(error.Message);
            return;
        }

        _state = Ready;
        int fd = _connection!.Handle;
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
            Console.Error.WriteLine($"[cushtyui] accessibility: {problem}");
        }
    }

    // How long a call to the bus or the registry may take while connecting.
    private const int CallTimeoutMs = 3000;

    private bool Connect()
    {
        // As in libatspi: an explicit bus address wins over asking the session bus.
        string? address = Environment.GetEnvironmentVariable("AT_SPI_BUS_ADDRESS");
        if (string.IsNullOrEmpty(address) && !AskSessionBus(out address))
        {
            return false;
        }

        _connection = DBusConnection.Open(address!, out string? problem);
        if (_connection == null)
        {
            Fail($"can't open the accessibility bus at {address}: {problem}");
            return false;
        }

        BusName = _connection.UniqueName;
        _wakeFd = Libc.eventfd(0, 0x80000 /* EFD_CLOEXEC */);

        _connection.AddMatch("type='signal',interface='org.a11y.atspi.Registry',member='EventListenerRegistered'");
        _connection.AddMatch("type='signal',interface='org.a11y.atspi.Registry',member='EventListenerDeregistered'");
        ReadRegisteredEvents();
        Embed();
        if (_trace)
        {
            Console.Error.WriteLine(
                $"[cushtyui] accessibility: on {address} as {BusName}, {_listeners.Count} event listeners");
        }

        return true;
    }

    private string? CallForString(
        DBusConnection connection, string destination, string path, string interfaceName, string method)
    {
        DBusMessage call = DBusMessage.MethodCall(destination, path, interfaceName, method);
        DBusMessage? reply = connection.Call(call, CallTimeoutMs, out _);
        if (reply == null)
        {
            return null;
        }

        _reader.Begin(reply);
        return _reader.Type == DBusType.String ? _reader.String() : null;
    }

    private bool AskSessionBus(out string? address)
    {
        address = null;
        string? sessionAddress = DBusConnection.SessionAddress;
        string? problem = "no DBUS_SESSION_BUS_ADDRESS or XDG_RUNTIME_DIR";
        using DBusConnection? session =
            sessionAddress == null ? null : DBusConnection.Open(sessionAddress, out problem);
        if (session == null)
        {
            Fail("no session bus: " + problem);
            return false;
        }

        // Toolkits connect only while accessibility is on (it is whenever an AT has asked for it).
        if (!_force && !StatusEnabled(session))
        {
            Fail("accessibility is off (org.a11y.Status); CUSHTY_ACCESSIBILITY=1 forces it");
            return false;
        }

        address = CallForString(session, "org.a11y.Bus", "/org/a11y/bus", "org.a11y.Bus", "GetAddress");
        if (string.IsNullOrEmpty(address))
        {
            Fail("no accessibility bus (org.a11y.Bus.GetAddress failed)");
            return false;
        }

        return true;
    }

    private bool StatusEnabled(DBusConnection session)
    {
        bool enabled = false;
        foreach (string property in (ReadOnlySpan<string>)["IsEnabled", "ScreenReaderEnabled"])
        {
            DBusMessage call = DBusMessage.MethodCall(
                "org.a11y.Bus", "/org/a11y/bus", "org.freedesktop.DBus.Properties", "Get");
            _writer.Begin(call);
            _writer.String("org.a11y.Status");
            _writer.String(property);
            DBusMessage? reply = session.Call(call, CallTimeoutMs, out _);
            if (reply == null)
            {
                return true; // no status to go by: connect anyway
            }

            _reader.Begin(reply);
            _reader.Enter();
            if (_reader.Type == DBusType.Boolean && _reader.Bool())
            {
                enabled = true;
            }
        }

        return enabled;
    }

    private void ReadRegisteredEvents()
    {
        DBusMessage call = DBusMessage.MethodCall(
            RegistryBus, "/org/a11y/atspi/registry", "org.a11y.atspi.Registry", "GetRegisteredEvents");
        DBusMessage? reply = _connection!.Call(call, CallTimeoutMs, out _);
        if (reply == null)
        {
            return;
        }

        _reader.Begin(reply);
        if (_reader.Type != DBusType.Array)
        {
            return;
        }

        _reader.Enter();
        while (_reader.Type == DBusType.Struct)
        {
            _reader.Enter();
            string bus = _reader.String(), ev = _reader.String();
            _reader.Leave();
            _listeners.Add((bus, ev));
        }

        Listening = _listeners.Count > 0;
    }

    private void Embed()
    {
        DBusMessage call = DBusMessage.MethodCall(RegistryBus, RootPath, "org.a11y.atspi.Socket", "Embed");
        _writer.Begin(call);
        _writer.Reference(BusName, RootPath);
        DBusMessage? reply = _connection!.Call(call, CallTimeoutMs, out string? error);
        if (reply == null)
        {
            throw new InvalidOperationException("the registry refused to embed the app: " + error);
        }

        _reader.Begin(reply);
        if (_reader.Type == DBusType.Struct)
        {
            _reader.Enter();
            _desktopBus = _reader.String();
            _desktopPath = _reader.String();
            _reader.Leave();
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
            if (_state == Ready && _connection != null)
            {
                bool connected = _connection.ReadAvailable();
                while (_connection.TryTake(out DBusMessage? message))
                {
                    try
                    {
                        OnMessage(message);
                    }
                    catch (Exception error)
                    {
                        // A message this can't answer must not stop the ones behind it.
                        Console.Error.WriteLine($"[cushtyui] accessibility: {error}");
                    }
                }

                if (!connected)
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

        _connection?.Dispose();
        _connection = null;

        if (_wakeFd >= 0)
        {
            Libc.close(_wakeFd);
        }

        _wakeFd = -1;
    }
}
