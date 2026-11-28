using System.Diagnostics;
using System.Runtime.InteropServices;
using GpuCs.Desktop;
using GpuCs.Platform.AtSpi;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

public class SystemPreferencesTests
{
    private const string Appearance = "org.freedesktop.appearance";
    private const string GnomeInterface = "org.gnome.desktop.interface";

    private static SceneApp TextApp()
    {
        return new SceneApp(ui =>
        {
            ui.Root.Fill(ui.Theme.Background).Direction(Axis.Row).Gap(8).Padding(16); // texts their own width
            ui.Text("Shopping list").Key(1);
            ui.Text("Total").Key(2).FontSize(20);
        });
    }

    // The OS's text size reached nothing: a page's text stayed at the theme's 14 px with GNOME's or KDE's text scaling
    // factor at 1.5 or Windows' Text size at 150 %. Every text's size is the page's times the OS's now.
    [Test]
    public async Task TextGrowsWithTheSystemsTextSizeAndFollowsItsChanges()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(TextApp(), new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        float plainWidth = host.Find("Shopping list").Bounds.Width;
        float totalWidth = host.Find("Total").Bounds.Width;

        host.SetSystemPreferences(reducedMotion: false, textScale: 1.5f);
        host.Settle();
        await Assert.That(host.Find("Shopping list").Bounds.Width / plainWidth).IsEqualTo(1.5f).Within(0.05f);
        await Assert.That(host.Find("Total").Bounds.Width / totalWidth).IsEqualTo(1.5f).Within(0.05f);

        host.SetSystemPreferences(reducedMotion: false, textScale: 1);
        host.Settle();
        await Assert.That(host.Find("Shopping list").Bounds.Width).IsEqualTo(plainWidth).Within(0.5f);
    }

    [Test]
    public async Task AWindowStartsAtTheSystemsTextSize()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var plain = new HeadlessHost(TextApp(), new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        using var large = new HeadlessHost(
            TextApp(), new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, TextScale = 1.25f });
        plain.Settle();
        large.Settle();
        float ratio = large.Find("Total").Bounds.Width / plain.Find("Total").Bounds.Width;
        await Assert.That(ratio).IsEqualTo(1.25f).Within(0.05f);
    }

    // The OS asking for less motion snaps changes whatever the app set; the app can ask for less on its own too.
    [Test]
    public async Task TheSystemsReducedMotionHoldsWhateverTheAppSet()
    {
        var app = TextApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 100 });
        app.ReducedMotion = false;
        host.SetSystemPreferences(reducedMotion: true, textScale: 1);
        host.Settle();
        await Assert.That(host.Ui.ReducedMotion).IsTrue();
        await Assert.That(app.ReducedMotion).IsTrue();

        host.SetSystemPreferences(reducedMotion: false, textScale: 1);
        await Assert.That(host.Ui.ReducedMotion).IsFalse();
        app.ReducedMotion = true;
        await Assert.That(host.Ui.ReducedMotion).IsTrue();
    }

    // Read from a settings portal of the test's own on a bus of its own: the first values, then a change the portal
    // signals, as GNOME's and KDE's do when the user moves a slider in their settings.
    [Test]
    public async Task ThePortalsValuesAreReadAndFollowed()
    {
        using FakePortal? portal = FakePortal.Start();
        if (portal == null)
        {
            Skip.Test("needs dbus-daemon and libdbus");
            return;
        }

        portal.Set(Appearance, "reduced-motion", 0u);
        portal.Set(GnomeInterface, "enable-animations", true);
        portal.Set(GnomeInterface, "text-scaling-factor", 1.25);
        int wakes = 0;
        using var preferences = new SystemPreferences(() => Interlocked.Increment(ref wakes), portal.Address);
        preferences.WaitForFirstRead();
        await Assert.That(preferences.TextScale).IsEqualTo(1.25f);
        await Assert.That(preferences.ReducedMotion).IsFalse();

        int wakesBefore = Volatile.Read(ref wakes);
        portal.Change(GnomeInterface, "enable-animations", false);
        await Assert.That(Until(() => preferences.ReducedMotion)).IsTrue();
        await Assert.That(Volatile.Read(ref wakes)).IsGreaterThan(wakesBefore); // the app's loop is woken

        portal.Change(GnomeInterface, "enable-animations", true);
        await Assert.That(Until(() => !preferences.ReducedMotion)).IsTrue();
        portal.Change(Appearance, "reduced-motion", 1u);
        await Assert.That(Until(() => preferences.ReducedMotion)).IsTrue();

        portal.Change(GnomeInterface, "text-scaling-factor", 9.0); // past what a desktop offers: held to 3
        await Assert.That(Until(() => preferences.TextScale == 3f)).IsTrue();

        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(TextApp(), new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        preferences.ApplyTo(host.Ui);
        await Assert.That(host.Ui.TextScale).IsEqualTo(3f);
        await Assert.That(host.Ui.ReducedMotion).IsTrue();
    }

    // GNOME's button layout comes with the other values off the app's thread, so the first window doesn't make a
    // portal call of its own for it, which waited up to 250 ms for an answer on the way to the window.
    [Test]
    public async Task TheButtonLayoutIsReadWithTheOtherValues()
    {
        using FakePortal? portal = FakePortal.Start();
        if (portal == null)
        {
            Skip.Test("needs dbus-daemon and libdbus");
            return;
        }

        portal.Set(GnomeInterface, "text-scaling-factor", 1.5);
        portal.Set("org.gnome.desktop.wm.preferences", "button-layout", "close,minimize:appmenu");
        using var preferences = new SystemPreferences(null, portal.Address);
        preferences.WaitForFirstRead();
        await Assert.That(preferences.TextScale).IsEqualTo(1.5f);
        await Assert.That(preferences.ButtonLayout).IsEqualTo("close,minimize:appmenu");
    }

    /// <summary>Whether <paramref name="condition"/> comes true within 5 s, as the watcher's thread hears a change.
    /// </summary>
    private static bool Until(Func<bool> condition)
    {
        var waited = Stopwatch.StartNew();
        while (!condition())
        {
            if (waited.ElapsedMilliseconds > 5000)
            {
                return false;
            }

            Thread.Sleep(5);
        }

        return true;
    }

    /// <summary>
    /// A session bus of the test's own (<c>dbus-daemon</c>) with an <c>org.freedesktop.portal.Desktop</c> that answers
    /// <c>Settings.ReadOne</c> from a table and signals <c>SettingChanged</c>.
    /// </summary>
    private sealed unsafe class FakePortal : IDisposable
    {
        private const uint DoNotQueue = 4; // DBUS_NAME_FLAG_DO_NOT_QUEUE
        private readonly Process _daemon;
        private readonly nint _bus;
        private readonly Dictionary<(string, string), object> _values = [];
        private readonly Lock _gate = new();
        private readonly GCHandle _self;
        private readonly Thread _thread;
        private readonly System.Collections.Concurrent.ConcurrentQueue<(string, string, object)> _changes = new();
        private volatile bool _stopped;

        public string Address { get; }

        private FakePortal(Process daemon, string address, nint bus)
        {
            _daemon = daemon;
            Address = address;
            _bus = bus;
            _self = GCHandle.Alloc(this);
            DBus.dbus_connection_add_filter(_bus, &Filter, GCHandle.ToIntPtr(_self), 0);
            _thread = new Thread(Serve) { IsBackground = true, Name = "fake portal" };
            _thread.Start();
        }

        public static FakePortal? Start()
        {
            if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/dbus-daemon")
                || !NativeLibrary.TryLoad("libdbus-1.so.3", out _))
            {
                return null;
            }

            var start = new ProcessStartInfo("dbus-daemon", "--session --nofork --print-address=1")
            {
                RedirectStandardOutput = true,
            };
            Process daemon = Process.Start(start)!;
            string? address = daemon.StandardOutput.ReadLine();
            if (string.IsNullOrEmpty(address))
            {
                daemon.Kill();
                daemon.Dispose();
                return null;
            }

            DBus.dbus_threads_init_default();
            DBus.Error dbusError;
            DBus.dbus_error_init(&dbusError);
            byte* addressText = DBus.Utf8(address);
            nint bus = DBus.dbus_connection_open_private(addressText, &dbusError);
            DBus.Free(addressText);
            byte* name = DBus.Utf8("org.freedesktop.portal.Desktop");
            bool ready = bus != 0
                && DBus.dbus_bus_register(bus, &dbusError) != 0
                && DBus.dbus_bus_request_name(bus, name, DoNotQueue, &dbusError) == 1; // primary owner
            DBus.Free(name);
            if (!ready)
            {
                DBus.dbus_error_free(&dbusError);
                daemon.Kill();
                daemon.Dispose();
                return null;
            }

            DBus.dbus_connection_set_exit_on_disconnect(bus, 0);
            return new FakePortal(daemon, address, bus);
        }

        public void Set(string settingsNamespace, string key, object value)
        {
            lock (_gate)
            {
                _values[(settingsNamespace, key)] = value;
            }
        }

        /// <summary>
        /// Changes a value and signals it, as a desktop's portal does, from the portal's own thread: libdbus's
        /// connection is used by one thread only.
        /// </summary>
        public void Change(string settingsNamespace, string key, object value)
        {
            Set(settingsNamespace, key, value);
            _changes.Enqueue((settingsNamespace, key, value));
        }

        private void Signal(string settingsNamespace, string key, object value)
        {
            byte* path = DBus.Utf8("/org/freedesktop/portal/desktop");
            byte* interfaceName = DBus.Utf8("org.freedesktop.portal.Settings");
            byte* member = DBus.Utf8("SettingChanged");
            nint signal = DBus.dbus_message_new_signal(path, interfaceName, member);
            DBus.Free(path);
            DBus.Free(interfaceName);
            DBus.Free(member);
            using (var writer = new DBusWriter())
            {
                writer.Begin(signal);
                writer.String(settingsNamespace);
                writer.String(key);
                WriteValue(writer, value);
            }

            DBus.dbus_connection_send(_bus, signal, null);
            DBus.dbus_message_unref(signal);
        }

        private static void WriteValue(DBusWriter writer, object value)
        {
            switch (value)
            {
                case bool flag:
                    writer.VariantBool(flag);
                    break;
                case uint number:
                    writer.VariantUInt32(number);
                    break;
                case double number:
                    writer.VariantDouble(number);
                    break;
                default:
                    writer.VariantString((string)value);
                    break;
            }
        }

        private void Serve()
        {
            while (!_stopped && DBus.dbus_connection_read_write(_bus, 10) != 0)
            {
                while (_changes.TryDequeue(out (string Namespace, string Key, object Value) change))
                {
                    Signal(change.Namespace, change.Key, change.Value);
                }

                while (DBus.dbus_connection_dispatch(_bus) == DBus.DispatchDataRemains)
                {
                }
            }
        }

        [UnmanagedCallersOnly]
        private static int Filter(nint connection, nint message, nint userData)
        {
            try
            {
                return ((FakePortal)GCHandle.FromIntPtr(userData).Target!).OnMessage(message);
            }
            catch (Exception)
            {
                return DBus.HandlerNotYetHandled;
            }
        }

        private int OnMessage(nint message)
        {
            if (DBus.dbus_message_get_type(message) != DBus.MessageMethodCall
                || DBus.Str(DBus.dbus_message_get_member(message)) != "ReadOne")
            {
                return DBus.HandlerNotYetHandled;
            }

            string settingsNamespace, key;
            using (var reader = new DBusReader())
            {
                reader.Begin(message);
                settingsNamespace = reader.String();
                key = reader.String();
            }

            object? value;
            lock (_gate)
            {
                _values.TryGetValue((settingsNamespace, key), out value);
            }

            nint reply;
            if (value == null)
            {
                byte* errorName = DBus.Utf8("org.freedesktop.portal.Error.NotFound");
                byte* errorText = DBus.Utf8("Requested setting not found");
                reply = DBus.dbus_message_new_error(message, errorName, errorText);
                DBus.Free(errorName);
                DBus.Free(errorText);
            }
            else
            {
                reply = DBus.dbus_message_new_method_return(message);
                using var writer = new DBusWriter();
                writer.Begin(reply);
                WriteValue(writer, value);
            }

            DBus.dbus_connection_send(_bus, reply, null);
            DBus.dbus_message_unref(reply);
            return DBus.HandlerHandled;
        }

        public void Dispose()
        {
            _stopped = true;
            _thread.Join();
            DBus.dbus_connection_close(_bus);
            DBus.dbus_connection_unref(_bus);
            _daemon.Kill();
            _daemon.WaitForExit();
            _daemon.Dispose();
        }
    }
}
