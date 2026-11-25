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
        try
        {
            return Read(settingsNamespace, key, timeoutMs);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or ArgumentException)
        {
            return null;
        }
    }

    private static string? Read(string settingsNamespace, string key, int timeoutMs)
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
                while (reader.Type == DBus.TypeVariant)
                {
                    reader.Enter(); // ReadOne answers v; the older Read wrapped it twice
                }

                return reader.Type == DBus.TypeString ? reader.String() : null;
            }
            finally
            {
                DBus.dbus_message_unref(reply);
            }
        }
        finally
        {
            DBus.dbus_connection_close(bus);
            DBus.dbus_connection_unref(bus);
        }
    }
}
