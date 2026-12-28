using System.Diagnostics;
using System.Runtime.InteropServices;
using CushtyUI.DesktopBus;
using CushtyUI.Hosting;
using CushtyUI.Platform.AtSpi;
using CushtyUI.Text;

namespace CushtyUI.Tests;

public class SystemPreferencesTests
{
    private const string Appearance = "org.freedesktop.appearance";
    private const string GnomeInterface = "org.gnome.desktop.interface";

    private static SceneApp TextApp()
    {
        return new SceneApp(ui =>
        {
            ui.Root.Fill(ui.Theme.Background).Direction(Axis.Row).Gap(8).Pad(16); // texts their own width
            ui.Text("Shopping list").Id(1);
            ui.Text("Total").Id(2).FontSize(20);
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
            Skip.Test("needs dbus-daemon");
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

    // The desktop's accent colour is three numbers together, and one outside 0 to 1 means it has none. A window has it
    // from its start, and a change reaches it as the other values do.
    [Test]
    public async Task TheDesktopsAccentColourIsReadAndFollowed()
    {
        using FakePortal? portal = FakePortal.Start();
        if (portal == null)
        {
            Skip.Test("needs dbus-daemon");
            return;
        }

        portal.Set(Appearance, "accent-color", (0.25, 0.5, 1.0));
        using var preferences = new SystemPreferences(null, portal.Address);
        preferences.WaitForFirstRead();
        await Assert.That(preferences.Accent).IsEqualTo(new ColorF(0.25f, 0.5f, 1));

        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(TextApp(), new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        preferences.ApplyTo(host.Ui);
        await Assert.That(host.Ui.SystemAccent).IsEqualTo(new ColorF(0.25f, 0.5f, 1));

        portal.Change(Appearance, "accent-color", (1.0, 0.5, 0.0));
        await Assert.That(Until(() => preferences.Accent == new ColorF(1, 0.5f, 0))).IsTrue();
        portal.Change(Appearance, "accent-color", (-1.0, -1.0, -1.0));
        await Assert.That(Until(() => preferences.Accent == null)).IsTrue();

        portal.Change(GnomeInterface, "text-scaling-factor", 1.5); // still listening
        await Assert.That(Until(() => preferences.TextScale == 1.5f)).IsTrue();
    }

    // GNOME's button layout comes with the other values off the app's thread, so the first window doesn't make a
    // portal call of its own for it, which waited up to 250 ms for an answer on the way to the window.
    [Test]
    public async Task TheButtonLayoutIsReadWithTheOtherValues()
    {
        using FakePortal? portal = FakePortal.Start();
        if (portal == null)
        {
            Skip.Test("needs dbus-daemon");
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
    private sealed class FakePortal : IDisposable
    {
        private const uint DoNotQueue = 4; // DBUS_NAME_FLAG_DO_NOT_QUEUE
        private const uint PrimaryOwner = 1; // DBUS_REQUEST_NAME_REPLY_PRIMARY_OWNER
        private readonly Process _daemon;
        private readonly DBusConnection _bus;
        private readonly Dictionary<(string, string), object> _values = [];
        private readonly Lock _gate = new();
        private readonly Thread _thread;
        private readonly System.Collections.Concurrent.ConcurrentQueue<(string, string, object)> _changes = new();
        private readonly DBusWriter _writer = new();
        private readonly DBusReader _reader = new();
        private volatile bool _stopped;

        public string Address { get; }

        private FakePortal(Process daemon, string address, DBusConnection bus)
        {
            _daemon = daemon;
            Address = address;
            _bus = bus;
            _thread = new Thread(Serve) { IsBackground = true, Name = "fake portal" };
            _thread.Start();
        }

        public static FakePortal? Start()
        {
            if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/dbus-daemon"))
            {
                return null;
            }

            var start = new ProcessStartInfo("dbus-daemon", "--session --nofork --print-address=1")
            {
                RedirectStandardOutput = true,
            };
            Process daemon = Process.Start(start)!;
            string? address = daemon.StandardOutput.ReadLine();
            DBusConnection? bus = string.IsNullOrEmpty(address) ? null : DBusConnection.Open(address, out _);
            if (bus == null || !OwnsThePortalsName(bus))
            {
                bus?.Dispose();
                daemon.Kill();
                daemon.Dispose();
                return null;
            }

            return new FakePortal(daemon, address!, bus);
        }

        private static bool OwnsThePortalsName(DBusConnection bus)
        {
            DBusMessage request = DBusMessage.MethodCall(
                "org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "RequestName");
            var writer = new DBusWriter();
            writer.Begin(request);
            writer.String("org.freedesktop.portal.Desktop");
            writer.UInt32(DoNotQueue);
            DBusMessage? reply = bus.Call(request, 3000, out _);
            if (reply == null)
            {
                return false;
            }

            var reader = new DBusReader();
            reader.Begin(reply);
            return reader.Type == DBusType.UInt32 && reader.UInt32() == PrimaryOwner;
        }

        public void Set(string settingsNamespace, string key, object value)
        {
            lock (_gate)
            {
                _values[(settingsNamespace, key)] = value;
            }
        }

        /// <summary>
        /// Changes a value and signals it, as a desktop's portal does, from the portal's own thread: the
        /// connection is used by one thread only.
        /// </summary>
        public void Change(string settingsNamespace, string key, object value)
        {
            Set(settingsNamespace, key, value);
            _changes.Enqueue((settingsNamespace, key, value));
        }

        private void Signal(string settingsNamespace, string key, object value)
        {
            DBusMessage signal = DBusMessage.Signal(
                "/org/freedesktop/portal/desktop", "org.freedesktop.portal.Settings", "SettingChanged");
            _writer.Begin(signal);
            _writer.String(settingsNamespace);
            _writer.String(key);
            WriteValue(_writer, value);
            _bus.Send(signal);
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
                case (double red, double green, double blue):
                    writer.Open(DBusType.Variant, "(ddd)");
                    writer.Open(DBusType.Struct);
                    writer.Double(red);
                    writer.Double(green);
                    writer.Double(blue);
                    writer.Close();
                    writer.Close();
                    break;
                default:
                    writer.VariantString((string)value);
                    break;
            }
        }

        private void Serve()
        {
            const int WakeEveryMs = 10;
            while (!_stopped && _bus.IsConnected)
            {
                _bus.Wait(WakeEveryMs);
                while (_changes.TryDequeue(out (string Namespace, string Key, object Value) change))
                {
                    Signal(change.Namespace, change.Key, change.Value);
                }

                _bus.ReadAvailable();
                while (_bus.TryTake(out DBusMessage message))
                {
                    OnMessage(message);
                }
            }
        }

        private void OnMessage(DBusMessage message)
        {
            if (message.Kind != DBusMessageKind.MethodCall || message.Member != "ReadOne")
            {
                return;
            }

            _reader.Begin(message);
            string settingsNamespace = _reader.String();
            string key = _reader.String();
            object? value;
            lock (_gate)
            {
                _values.TryGetValue((settingsNamespace, key), out value);
            }

            DBusMessage reply;
            if (value == null)
            {
                reply = DBusMessage.Error(
                    message, "org.freedesktop.portal.Error.NotFound", "Requested setting not found");
            }
            else
            {
                reply = DBusMessage.MethodReturn(message);
                _writer.Begin(reply);
                WriteValue(_writer, value);
            }

            _bus.Send(reply);
        }

        public void Dispose()
        {
            _stopped = true;
            _thread.Join();
            _bus.Dispose();
            _daemon.Kill();
            _daemon.WaitForExit();
            _daemon.Dispose();
        }
    }
}
