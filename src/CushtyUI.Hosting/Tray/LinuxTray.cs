using System.Runtime.Versioning;
using CushtyUI.DesktopBus;
using CushtyUI.Platform;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Hosting.Tray;

/// <summary>
/// A Linux desktop's tray, where it has one: the desktop's watcher (<c>org.kde.StatusNotifierWatcher</c>) is told of
/// each icon, a <see cref="StatusNotifierItem"/>, and again when it comes later or starts again. Where there is no
/// watcher, or nothing that shows its icons, there is no tray.
/// <para>
/// A thread of its own sleeps in <c>poll</c> until the bus has something for the icons, wakes the app's loop and
/// waits: everything is read and answered on the app's thread, in <see cref="Pump"/>.
/// </para>
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe class LinuxTray : SystemTray
{
    /// <summary>The watcher's name on the bus, and its interface.</summary>
    public const string Watcher = "org.kde.StatusNotifierWatcher";
    /// <summary>Where the watcher is.</summary>
    public const string WatcherPath = "/StatusNotifierWatcher";

    private const int CallTimeoutMs = 1000;

    private readonly Action _wake;
    private readonly string? _address;
    private readonly DBusConnection? _bus;
    private readonly DBusReader _reader = new();
    private readonly AutoResetEvent _answered = new(false);
    private readonly Thread? _thread;
    private readonly int _wakeFd = -1;
    private readonly string _id;
    private readonly List<DBusConnection> _followed = []; // those the thread was last given
    private int[] _waitedOn = []; // each one's descriptor, for the thread
    private volatile bool _pending, _stopped;
    private string? _watcher; // the connection that is the watcher, null with none
    private bool _hasTray;
    private SystemTheme _theme;

    public LinuxTray(Action wake) : this(wake, DBusConnection.SessionAddress)
    {
    }

    /// <summary>On the bus at <paramref name="address"/>, the session's for an app.</summary>
    internal LinuxTray(Action wake, string? address) : base(wake)
    {
        const int NonBlockingCloseOnExec = 0x80800; // EFD_NONBLOCK | EFD_CLOEXEC
        (_wake, _address) = (wake, address);
        _id = Path.GetFileNameWithoutExtension(Environment.ProcessPath) ?? "app";
        _bus = address == null ? null : DBusConnection.Open(address, out _, CallTimeoutMs);
        if (_bus == null)
        {
            return;
        }

        _bus.AddMatch(
            $"type='signal',sender='org.freedesktop.DBus',member='NameOwnerChanged',arg0='{Watcher}'", CallTimeoutMs);
        _bus.AddMatch($"type='signal',interface='{Watcher}',path='{WatcherPath}'", CallTimeoutMs);
        AskWatcher();
        _wakeFd = Libc.eventfd(0, NonBlockingCloseOnExec);
        FollowConnections();
        _thread = new Thread(Wait) { IsBackground = true, Name = "CushtyUI tray" };
        _thread.Start();
    }

    public override bool HasTray => _hasTray;

    public override void Pump()
    {
        if (_pending)
        {
            _pending = false;
            try
            {
                Answer();
            }
            finally
            {
                _answered.Set();
            }
        }

        base.Pump();
    }

    public override void AfterCommit()
    {
        // The panel's colours go with the desktop's, which the window hears of.
        if (Entries.Count > 0 && Entries[0].Window.Ui is { } ui && ui.SystemTheme != _theme)
        {
            _theme = ui.SystemTheme;
            PutAllAgain();
        }

        base.AfterCommit();
        FollowConnections();
    }

    protected override void Put(TrayEntry entry)
    {
        if (_watcher == null)
        {
            return; // every icon is put again when there is one
        }

        var item = entry.Shown as StatusNotifierItem;
        bool isNew = item is not { Bus.IsConnected: true };
        if (isNew)
        {
            if (DBusConnection.Open(_address!, out _, CallTimeoutMs) is not { } bus)
            {
                return;
            }

            item?.Dispose();
            entry.Shown = item = new StatusNotifierItem(bus, entry, _id);
        }

        item!.Show(entry.Look, Ink);
        if (isNew)
        {
            item.Register();
        }
    }

    public override void Dispose()
    {
        _stopped = true;
        _answered.Set();
        WakeThread();
        bool ended = _thread?.Join(TimeSpan.FromSeconds(2)) ?? true;
        base.Dispose();
        _bus?.Dispose();
        if (ended && _wakeFd >= 0)
        {
            Libc.close(_wakeFd);
        }
    }

    // Light on a dark panel, dark on a light one; GNOME's is dark whichever the apps are.
    private ColorF Ink
    {
        get
        {
            const float LightInk = 0.95f, DarkInk = 0.14f;
            string desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "";
            bool dark = _theme == SystemTheme.Light && !desktop.Contains("GNOME", StringComparison.OrdinalIgnoreCase);
            float ink = dark ? DarkInk : LightInk;
            return new ColorF(ink, ink, ink);
        }
    }

    // The app's thread: what each connection has brought.
    private void Answer()
    {
        bool open = _bus!.ReadAvailable();
        bool changed = !open;
        while (_bus.TryTake(out DBusMessage message))
        {
            changed |= message.Kind == DBusMessageKind.Signal
                && message.Member is "NameOwnerChanged" or "StatusNotifierHostRegistered"
                    or "StatusNotifierHostUnregistered";
        }

        foreach (TrayEntry entry in Entries)
        {
            (entry.Shown as StatusNotifierItem)?.Pump();
        }

        if (changed)
        {
            bool had = _hasTray;
            AskWatcher();
            if (_hasTray != had)
            {
                HasTrayChanged?.Invoke();
            }
        }

        FollowConnections();
    }

    // Whether there is a watcher, and something showing its icons. A new watcher knows of none of ours.
    private void AskWatcher()
    {
        string? before = _watcher;
        _watcher = OwnerOfWatcher();
        _hasTray = _watcher != null && HasHost();
        if (_watcher != null && _watcher != before)
        {
            foreach (TrayEntry entry in Entries)
            {
                (entry.Shown as StatusNotifierItem)?.Register();
            }

            PutAllAgain();
        }
    }

    private string? OwnerOfWatcher()
    {
        const string Bus = "org.freedesktop.DBus";
        var call = DBusMessage.MethodCall(Bus, "/org/freedesktop/DBus", Bus, "GetNameOwner");
        var writer = new DBusWriter();
        writer.Begin(call);
        writer.String(Watcher);
        if (_bus!.Call(call, CallTimeoutMs, out _) is not { } answer)
        {
            return null;
        }

        _reader.Begin(answer);
        return _reader.String();
    }

    private bool HasHost()
    {
        var call = DBusMessage.MethodCall(Watcher, WatcherPath, "org.freedesktop.DBus.Properties", "Get");
        var writer = new DBusWriter();
        writer.Begin(call);
        writer.String(Watcher);
        writer.String("IsStatusNotifierHostRegistered");
        if (_bus!.Call(call, CallTimeoutMs, out _) is not { } answer)
        {
            return false;
        }

        _reader.Begin(answer);
        _reader.Enter();
        return _reader.Type == DBusType.Boolean && _reader.Bool();
    }

    // Gives the thread the connections there are now, waking it when they aren't those it waits on. Told apart by the
    // connection, not its descriptor: a new one takes the number of one just closed, which the thread still waits on.
    private void FollowConnections()
    {
        if (_bus == null || IsFollowed())
        {
            return;
        }

        _followed.Clear();
        for (int index = -1; index < Entries.Count; index++)
        {
            if (Connection(index) is { } connection)
            {
                _followed.Add(connection);
            }
        }

        Volatile.Write(ref _waitedOn, [.. _followed.Select(static connection => connection.Handle)]);
        WakeThread();
    }

    // Asked after every batch, so it allocates nothing.
    private bool IsFollowed()
    {
        int followed = 0;
        for (int index = -1; index < Entries.Count; index++)
        {
            if (Connection(index) is not { } connection)
            {
                continue;
            }

            if (followed == _followed.Count || _followed[followed] != connection)
            {
                return false;
            }

            followed++;
        }

        return followed == _followed.Count;
    }

    // An icon's open connection, or the tray's own for -1; null for one closed or not opened yet.
    private DBusConnection? Connection(int index)
    {
        DBusConnection? connection = index < 0 ? _bus : (Entries[index].Shown as StatusNotifierItem)?.Bus;
        return connection is { IsConnected: true } ? connection : null;
    }

    private void WakeThread()
    {
        if (_wakeFd >= 0)
        {
            ulong one = 1;
            Libc.write(_wakeFd, &one, sizeof(ulong));
        }
    }

    // The tray's own thread.
    private void Wait()
    {
        while (!_stopped)
        {
            int[] connections = Volatile.Read(ref _waitedOn);
            var waits = new PollFd[connections.Length + 1];
            waits[0] = new PollFd { Fd = _wakeFd, Events = Libc.PollIn };
            for (int index = 0; index < connections.Length; index++)
            {
                waits[index + 1] = new PollFd { Fd = connections[index], Events = Libc.PollIn };
            }

            if (!WaitOn(waits))
            {
                continue; // the connections changed, or it is to end
            }

            _pending = true;
            _wake();
            while (!_stopped && !_answered.WaitOne(1000))
            {
            }
        }
    }

    // True once a connection has something, false when only the thread itself was woken.
    private bool WaitOn(PollFd[] waits)
    {
        fixed (PollFd* first = waits)
        {
            while (Libc.poll(first, (nuint)waits.Length, -1) < 0 && !_stopped)
            {
            }
        }

        if (waits[0].Revents != 0)
        {
            ulong count;
            Libc.read(_wakeFd, &count, sizeof(ulong));
        }

        return Array.Exists(waits[1..], static wait => wait.Revents != 0);
    }
}
