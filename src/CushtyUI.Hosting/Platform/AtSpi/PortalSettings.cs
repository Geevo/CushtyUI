using CushtyUI.DesktopBus;

namespace CushtyUI.Platform.AtSpi;

/// <summary>
/// The desktop's settings as the XDG settings portal gives them (<c>org.freedesktop.portal.Settings.ReadOne</c>),
/// where GTK reads them in a sandbox and GNOME keeps them in GSettings rather than a file.
/// </summary>
internal static class PortalSettings
{
    private const string SettingsInterface = "org.freedesktop.portal.Settings";

    /// <summary>
    /// A string setting, such as <c>org.gnome.desktop.wm.preferences</c> <c>button-layout</c>; null with no session
    /// bus, no portal, no such setting or no answer within <paramref name="timeoutMs"/>.
    /// </summary>
    public static string? ReadString(string settingsNamespace, string key, int timeoutMs = 250)
    {
        return Read(settingsNamespace, key, timeoutMs) as string;
    }

    /// <summary>
    /// A setting as what it is: a string, bool, double, uint or int, or three doubles together (a colour); null as
    /// for <see cref="ReadString"/>.
    /// </summary>
    public static object? Read(string settingsNamespace, string key, int timeoutMs = 250)
    {
        string? address = DBusConnection.SessionAddress;
        if (address == null)
        {
            return null;
        }

        try
        {
            using DBusConnection? bus = DBusConnection.Open(address, out _, timeoutMs);
            return bus == null ? null : ReadOne(bus, settingsNamespace, key, timeoutMs);
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException)
        {
            return null;
        }
    }

    private static object? ReadOne(DBusConnection bus, string settingsNamespace, string key, int timeoutMs)
    {
        DBusMessage call = DBusMessage.MethodCall(
            "org.freedesktop.portal.Desktop", "/org/freedesktop/portal/desktop", SettingsInterface, "ReadOne");
        var writer = new DBusWriter();
        writer.Begin(call);
        writer.String(settingsNamespace);
        writer.String(key);
        DBusMessage? reply = bus.Call(call, timeoutMs, out _);
        if (reply == null)
        {
            return null;
        }

        var reader = new DBusReader();
        reader.Begin(reply);
        return Value(reader); // ReadOne answers v; the older Read wrapped it twice
    }

    /// <summary>The value at the reader, through any variants round it.</summary>
    private static object? Value(DBusReader reader)
    {
        while (reader.Type == DBusType.Variant)
        {
            reader.Enter();
        }

        return reader.Type switch
        {
            DBusType.String => reader.String(),
            DBusType.Boolean => reader.Bool(),
            DBusType.Double => reader.Double(),
            DBusType.UInt32 => reader.UInt32(),
            DBusType.Int32 => reader.Int32(),
            DBusType.Struct => ThreeDoubles(reader),
            _ => null,
        };
    }

    /// <summary>The struct at the reader as three doubles, a colour's; null for one that holds anything else.</summary>
    private static object? ThreeDoubles(DBusReader reader)
    {
        reader.Enter();
        Span<double> values = stackalloc double[3];
        for (int i = 0; i < values.Length; i++)
        {
            if (reader.Type != DBusType.Double)
            {
                return null;
            }

            values[i] = reader.Double();
        }

        return reader.Type == DBusType.Invalid ? (values[0], values[1], values[2]) : null;
    }

    /// <summary>
    /// Reads <paramref name="keys"/> (namespace and key) and then follows them: a thread of its own, on a connection of
    /// its own, gives each one's value to <paramref name="changed"/> as it reads it and again as the portal says it
    /// changed (<c>SettingChanged</c>). Null with no session bus; a setting the portal hasn't is never given.
    /// <see cref="PortalWatch.WaitForFirstRead"/> waits for the first values. <paramref name="busAddress"/> is the
    /// session bus's by default; a test gives a bus of its own.
    /// </summary>
    public static PortalWatch? Watch(
        (string Namespace, string Key)[] keys, Action<string, string, object?> changed, string? busAddress = null)
    {
        string? address = busAddress ?? DBusConnection.SessionAddress;
        return address == null ? null : new PortalWatch(keys, changed, address);
    }

    /// <summary>A thread following settings; <see cref="Watch"/>.</summary>
    public sealed class PortalWatch : IDisposable
    {
        private readonly (string Namespace, string Key)[] _keys;
        private readonly Action<string, string, object?> _changed;
        private readonly ManualResetEventSlim _firstRead = new(false);
        private readonly string _busAddress;
        private volatile bool _stopped;

        internal PortalWatch(
            (string Namespace, string Key)[] keys, Action<string, string, object?> changed, string busAddress)
        {
            _busAddress = busAddress;
            _keys = keys;
            _changed = changed;
            new Thread(Run) { IsBackground = true, Name = "CushtyUI settings" }.Start();
        }

        /// <summary>Waits up to <paramref name="timeoutMs"/> for the first values; false if they didn't come.</summary>
        public bool WaitForFirstRead(int timeoutMs) => _firstRead.Wait(timeoutMs);

        private void Run()
        {
            try
            {
                Follow();
            }
            catch (Exception error) when (error is ArgumentException or InvalidDataException)
            {
                Console.Error.WriteLine($"[cushtyui] settings: {error.Message}");
            }
            finally
            {
                _firstRead.Set();
            }
        }

        private void Follow()
        {
            using DBusConnection? bus = DBusConnection.Open(_busAddress, out _);
            if (bus == null)
            {
                return;
            }

            foreach ((string settingsNamespace, string key) in _keys)
            {
                if (ReadOne(bus, settingsNamespace, key, 250) is { } value)
                {
                    _changed(settingsNamespace, key, value);
                }
            }

            _firstRead.Set();
            if (!bus.AddMatch($"type='signal',interface='{SettingsInterface}',member='SettingChanged'"))
            {
                return;
            }

            // Wakes at least once a second to see whether it was stopped.
            const int WakeEveryMs = 1000;
            var reader = new DBusReader();
            while (!_stopped && bus.IsConnected)
            {
                bus.Wait(WakeEveryMs);
                bus.ReadAvailable();
                while (bus.TryTake(out DBusMessage message))
                {
                    OnMessage(message, reader);
                }
            }
        }

        private void OnMessage(DBusMessage message, DBusReader reader)
        {
            bool settingChanged = message.Kind == DBusMessageKind.Signal && message.Interface == SettingsInterface
                && message.Member == "SettingChanged";
            if (!settingChanged)
            {
                return;
            }

            reader.Begin(message);
            string settingsNamespace = reader.String();
            string key = reader.String();
            foreach ((string watchedNamespace, string watchedKey) in _keys)
            {
                if (watchedNamespace == settingsNamespace && watchedKey == key)
                {
                    _changed(settingsNamespace, key, Value(reader));
                    break;
                }
            }
        }

        public void Dispose()
        {
            _stopped = true; // the thread ends within a second
        }
    }
}
