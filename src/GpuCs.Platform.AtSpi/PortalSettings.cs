using System.Runtime.InteropServices;

namespace GpuCs.Platform.AtSpi;

/// <summary>
/// The desktop's settings as the XDG settings portal gives them (<c>org.freedesktop.portal.Settings.ReadOne</c>),
/// where GTK reads them in a sandbox and GNOME keeps them in GSettings rather than a file.
/// </summary>
public static unsafe class PortalSettings
{
    /// <summary>
    /// A string setting, such as <c>org.gnome.desktop.wm.preferences</c> <c>button-layout</c>; null with no session
    /// bus,
    /// no portal, no such setting or no answer within <paramref name="timeoutMs"/>.
    /// </summary>
    public static string? ReadString(string settingsNamespace, string key, int timeoutMs = 250)
    {
        return Read(settingsNamespace, key, timeoutMs) as string;
    }

    /// <summary>
    /// A setting as what it is: a string, bool, double, uint or int; null as for <see cref="ReadString"/>.
    /// </summary>
    public static object? Read(string settingsNamespace, string key, int timeoutMs = 250)
    {
        try
        {
            return ReadOnNewConnection(settingsNamespace, key, timeoutMs);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or ArgumentException)
        {
            return null;
        }
    }

    private static object? ReadOnNewConnection(string settingsNamespace, string key, int timeoutMs)
    {
        DBus.Error dbusError;
        DBus.dbus_error_init(&dbusError);
        nint bus = DBus.dbus_bus_get_private(DBus.BusSession, &dbusError);
        if (bus == 0)
        {
            DBus.dbus_error_free(&dbusError);
            return null;
        }

        DBus.dbus_connection_set_exit_on_disconnect(bus, 0);
        try
        {
            return ReadOne(bus, settingsNamespace, key, timeoutMs);
        }
        finally
        {
            DBus.dbus_connection_close(bus);
            DBus.dbus_connection_unref(bus);
        }
    }

    private static object? ReadOne(nint bus, string settingsNamespace, string key, int timeoutMs)
    {
        DBus.Error dbusError;
        DBus.dbus_error_init(&dbusError);
        {
            byte* destination = DBus.Utf8("org.freedesktop.portal.Desktop");
            byte* path = DBus.Utf8("/org/freedesktop/portal/desktop");
            byte* interfaceName = DBus.Utf8("org.freedesktop.portal.Settings");
            byte* method = DBus.Utf8("ReadOne");
            nint message = DBus.dbus_message_new_method_call(destination, path, interfaceName, method);
            DBus.Free(destination);
            DBus.Free(path);
            DBus.Free(interfaceName);
            DBus.Free(method);
            using (var writer = new DBusWriter())
            {
                writer.Begin(message);
                writer.String(settingsNamespace);
                writer.String(key);
            }

            nint reply = DBus.dbus_connection_send_with_reply_and_block(bus, message, timeoutMs, &dbusError);
            DBus.dbus_message_unref(message);
            if (reply == 0)
            {
                DBus.dbus_error_free(&dbusError);
                return null;
            }

            try
            {
                using var reader = new DBusReader();
                reader.Begin(reply);
                return Value(reader); // ReadOne answers v; the older Read wrapped it twice
            }
            finally
            {
                DBus.dbus_message_unref(reply);
            }
        }
    }

    /// <summary>The value at the reader, through any variants round it.</summary>
    private static object? Value(DBusReader reader)
    {
        while (reader.Type == DBus.TypeVariant)
        {
            reader.Enter();
        }

        return reader.Type switch
        {
            DBus.TypeString => reader.String(),
            DBus.TypeBoolean => reader.Bool(),
            DBus.TypeDouble => reader.Double(),
            DBus.TypeUInt32 => reader.UInt32(),
            DBus.TypeInt32 => reader.Int32(),
            _ => null,
        };
    }

    /// <summary>
    /// Reads <paramref name="keys"/> (namespace and key) and then follows them: a thread of its own, on a connection of
    /// its own, gives each one's value to <paramref name="changed"/> as it reads it and again as the portal says it
    /// changed (<c>SettingChanged</c>). Null with no session bus or no libdbus; a setting the portal hasn't is never
    /// given. <see cref="PortalWatch.WaitForFirstRead"/> waits for the first values. <paramref name="busAddress"/>
    /// is the session bus's by default; a test gives a bus of its own.
    /// </summary>
    public static PortalWatch? Watch(
        (string Namespace, string Key)[] keys, Action<string, string, object?> changed, string? busAddress = null)
    {
        try
        {
            if (!NativeLibrary.TryLoad("libdbus-1.so.3", out nint library))
            {
                return null;
            }

            NativeLibrary.Free(library);
            return new PortalWatch(keys, changed, busAddress);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>A thread following settings; <see cref="Watch"/>.</summary>
    public sealed class PortalWatch : IDisposable
    {
        private readonly (string Namespace, string Key)[] _keys;
        private readonly Action<string, string, object?> _changed;
        private readonly ManualResetEventSlim _firstRead = new(false);
        private readonly GCHandle _self;
        private readonly string? _busAddress;
        private volatile bool _stopped;

        internal PortalWatch(
            (string Namespace, string Key)[] keys, Action<string, string, object?> changed, string? busAddress)
        {
            _busAddress = busAddress;
            _keys = keys;
            _changed = changed;
            _self = GCHandle.Alloc(this);
            new Thread(Run) { IsBackground = true, Name = "gpu-cs settings" }.Start();
        }

        /// <summary>Waits up to <paramref name="timeoutMs"/> for the first values; false if they didn't come.</summary>
        public bool WaitForFirstRead(int timeoutMs) => _firstRead.Wait(timeoutMs);

        private void Run()
        {
            try
            {
                Follow();
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException
                or ArgumentException)
            {
                Console.Error.WriteLine($"[gpu-cs] settings: {error.Message}");
            }
            finally
            {
                _firstRead.Set();
            }
        }

        private void Follow()
        {
            DBus.Error dbusError;
            DBus.dbus_error_init(&dbusError);
            nint bus = Connect(&dbusError);
            if (bus == 0)
            {
                DBus.dbus_error_free(&dbusError);
                return;
            }

            DBus.dbus_connection_set_exit_on_disconnect(bus, 0);
            try
            {
                foreach ((string settingsNamespace, string key) in _keys)
                {
                    if (ReadOne(bus, settingsNamespace, key, 250) is { } value)
                    {
                        _changed(settingsNamespace, key, value);
                    }
                }

                _firstRead.Set();
                DBus.dbus_connection_add_filter(bus, &Filter, GCHandle.ToIntPtr(_self), 0);
                byte* rule = DBus.Utf8(
                    "type='signal',interface='org.freedesktop.portal.Settings',member='SettingChanged'");
                DBus.dbus_bus_add_match(bus, rule, &dbusError);
                DBus.Free(rule);
                if (DBus.dbus_error_is_set(&dbusError) != 0)
                {
                    DBus.dbus_error_free(&dbusError);
                    return;
                }

                // Wakes at least once a second to see whether it was stopped.
                while (!_stopped && DBus.dbus_connection_read_write(bus, 1000) != 0)
                {
                    while (DBus.dbus_connection_dispatch(bus) == DBus.DispatchDataRemains)
                    {
                    }
                }
            }
            finally
            {
                DBus.dbus_connection_close(bus);
                DBus.dbus_connection_unref(bus);
            }
        }

        private nint Connect(DBus.Error* dbusError)
        {
            if (_busAddress == null)
            {
                return DBus.dbus_bus_get_private(DBus.BusSession, dbusError);
            }

            byte* address = DBus.Utf8(_busAddress);
            nint bus = DBus.dbus_connection_open_private(address, dbusError);
            DBus.Free(address);
            if (bus != 0 && DBus.dbus_bus_register(bus, dbusError) == 0)
            {
                DBus.dbus_connection_close(bus);
                DBus.dbus_connection_unref(bus);
                return 0;
            }

            return bus;
        }

        [UnmanagedCallersOnly]
        private static int Filter(nint connection, nint message, nint userData)
        {
            // Native callback: nothing may escape.
            try
            {
                return ((PortalWatch)GCHandle.FromIntPtr(userData).Target!).OnMessage(message);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"[gpu-cs] settings: {error.Message}");
                return DBus.HandlerNotYetHandled;
            }
        }

        private int OnMessage(nint message)
        {
            if (DBus.dbus_message_get_type(message) != DBus.MessageSignal
                || DBus.Str(DBus.dbus_message_get_member(message)) != "SettingChanged")
            {
                return DBus.HandlerNotYetHandled;
            }

            using var reader = new DBusReader();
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

            return DBus.HandlerHandled;
        }

        public void Dispose()
        {
            _stopped = true; // the thread ends within a second; its GCHandle stays, as the thread may still read it
        }
    }
}
