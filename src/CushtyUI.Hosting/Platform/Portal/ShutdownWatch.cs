using CushtyUI.DesktopBus;

namespace CushtyUI.Platform.Portal;

/// <summary>
/// Linux: hears the computer shutting down from logind, in time for the app to save. It holds a delay inhibitor
/// (logind's <c>Inhibit("shutdown", ..., "delay")</c>), so logind waits for it, up to its InhibitDelayMaxSec (5 s by
/// default), once it says <c>PrepareForShutdown(true)</c>; the app is asked, and the inhibitor let go once it has
/// answered. Without a system bus or logind, it does nothing.
/// </summary>
internal sealed class ShutdownWatch : IDisposable
{
    private const string Login = "org.freedesktop.login1";
    private const string LoginPath = "/org/freedesktop/login1";
    private const string Manager = "org.freedesktop.login1.Manager";

    private readonly Action _wake;
    private readonly string _who;
    private int _inhibitor = -1;
    private volatile bool _stopped, _shuttingDown;

    private ShutdownWatch(string who, Action wake)
    {
        _who = who;
        _wake = wake;
        new Thread(Run) { IsBackground = true, Name = "CushtyUI shutdown" }.Start();
    }

    /// <summary>Starts watching on its own thread (Linux only; null elsewhere).</summary>
    public static ShutdownWatch? Start(string who, Action wake) =>
        OperatingSystem.IsLinux() ? new ShutdownWatch(who, wake) : null;

    /// <summary>
    /// The computer started shutting down since the app last heard: true once, on the app thread, which then asks
    /// the app and calls <see cref="Answered"/>.
    /// </summary>
    public bool TakeShutdown()
    {
        if (!_shuttingDown)
        {
            return false;
        }

        _shuttingDown = false;
        return true;
    }

    /// <summary>The app has answered: logind may go on.</summary>
    public void Answered()
    {
        int inhibitor = Interlocked.Exchange(ref _inhibitor, -1);
        if (inhibitor >= 0)
        {
            DBusConnection.CloseFd(inhibitor);
        }
    }

    private void Run()
    {
        try
        {
            Follow();
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException)
        {
            Console.Error.WriteLine($"[cushtyui] shutdown watch: {error.Message}");
        }
    }

    private void Follow()
    {
        using DBusConnection? bus = DBusConnection.Open(DBusConnection.SystemAddress, out _, unixFds: true);
        if (bus == null
            || !bus.AddMatch($"type='signal',interface='{Manager}',member='PrepareForShutdown',path='{LoginPath}'")
            || !Inhibit(bus))
        {
            return;
        }

        const int WakeEveryMs = 1000; // to see whether it was stopped
        var reader = new DBusReader();
        while (!_stopped && bus.IsConnected)
        {
            bus.Wait(WakeEveryMs);
            bus.ReadAvailable();
            while (bus.TryTake(out DBusMessage message))
            {
                bool prepare = message.Kind == DBusMessageKind.Signal && message.Interface == Manager
                    && message.Member == "PrepareForShutdown";
                if (!prepare)
                {
                    continue;
                }

                reader.Begin(message);
                if (reader.Bool())
                {
                    _shuttingDown = true;
                    _wake();
                }
                else
                {
                    Inhibit(bus); // the shutdown was called off: hold logind again for the next
                }
            }
        }

        Answered();
    }

    // Takes a delay inhibitor, the file descriptor logind waits on until it is closed.
    private bool Inhibit(DBusConnection bus)
    {
        DBusMessage call = DBusMessage.MethodCall(Login, LoginPath, Manager, "Inhibit");
        var writer = new DBusWriter();
        writer.Begin(call);
        writer.String("shutdown");
        writer.String(_who);
        writer.String("Saving before the computer shuts down");
        writer.String("delay");
        if (bus.Call(call, 3000, out _) == null || !bus.TryTakeFd(out int fd))
        {
            return false;
        }

        Answered(); // one held at a time
        Volatile.Write(ref _inhibitor, fd);
        return true;
    }

    public void Dispose()
    {
        _stopped = true; // the thread ends within a second, letting the inhibitor go
    }
}
