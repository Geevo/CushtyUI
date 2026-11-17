namespace GpuCs.Platform.AtSpi;

/// <summary>
/// The desktop's settings as the XDG settings portal gives them (<c>org.freedesktop.portal.Settings.ReadOne</c>),
/// where GTK reads them in a sandbox and GNOME keeps them in GSettings rather than a file.
/// </summary>
public static unsafe class PortalSettings
{
    /// <summary>
    /// A string setting, such as <c>org.gnome.desktop.wm.preferences</c> <c>button-layout</c>; null with no session bus,
    /// no portal, no such setting or no answer within <paramref name="timeoutMs"/>.
    /// </summary>
    public static string? ReadString(string ns, string key, int timeoutMs = 250)
    {
        try { return Read(ns, key, timeoutMs); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ArgumentException) { return null; }
    }

    private static string? Read(string ns, string key, int timeoutMs)
    {
        DBus.Error err;
        DBus.dbus_error_init(&err);
        nint bus = DBus.dbus_bus_get_private(DBus.BusSession, &err);
        if (bus == 0) { DBus.dbus_error_free(&err); return null; }
        DBus.dbus_connection_set_exit_on_disconnect(bus, 0);
        try
        {
            byte* d = DBus.Utf8("org.freedesktop.portal.Desktop"), p = DBus.Utf8("/org/freedesktop/portal/desktop"),
                i = DBus.Utf8("org.freedesktop.portal.Settings"), m = DBus.Utf8("ReadOne");
            nint msg = DBus.dbus_message_new_method_call(d, p, i, m);
            DBus.Free(d); DBus.Free(p); DBus.Free(i); DBus.Free(m);
            using (var w = new DBusWriter())
            {
                w.Begin(msg);
                w.String(ns);
                w.String(key);
            }
            nint reply = DBus.dbus_connection_send_with_reply_and_block(bus, msg, timeoutMs, &err);
            DBus.dbus_message_unref(msg);
            if (reply == 0) { DBus.dbus_error_free(&err); return null; }
            try
            {
                using var r = new DBusReader();
                r.Begin(reply);
                while (r.Type == DBus.TypeVariant) r.Enter(); // ReadOne answers v; the older Read wrapped it twice
                return r.Type == DBus.TypeString ? r.String() : null;
            }
            finally { DBus.dbus_message_unref(reply); }
        }
        finally
        {
            DBus.dbus_connection_close(bus);
            DBus.dbus_connection_unref(bus);
        }
    }
}
