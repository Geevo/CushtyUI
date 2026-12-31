using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using CushtyUI.DesktopBus;
using CushtyUI.Hosting;
using CushtyUI.Hosting.Tray;
using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI.Tests;

// What a Linux desktop is told of a tray icon and is answered when it asks: on a bus of the test's own, with a watcher
// of the test's on it.
[NotInParallel("tray bus")]
[SupportedOSPlatform("linux")]
public sealed class LinuxTrayTests
{
    private const string Item = "org.kde.StatusNotifierItem", Properties = "org.freedesktop.DBus.Properties";
    private const string Menu = "com.canonical.dbusmenu";

    private static TrayDesktop Desktop(bool watcher = true)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/dbus-daemon"))
        {
            Skip.Test("needs dbus-daemon on Linux");
        }

        return new TrayDesktop(watcher);
    }

    private static HeadlessHost Open(TrayApp app, TrayDesktop desktop) => new(app, new HeadlessOptions
    {
        Window = new WindowOptions { Width = 320, Height = 200 },
        Tray = new LinuxTray(static () => { }, desktop.Address),
        Render = false,
    });

    [Test]
    public async Task TheDesktopIsToldOfAnIconAndAsksWhatItIs()
    {
        using TrayDesktop desktop = Desktop();
        using HeadlessHost host = Open(new TrayApp(), desktop);
        string item = desktop.WaitForItem(host, 1);
        string all = desktop.Ask(host, item, "/StatusNotifierItem", Properties, "GetAll", Item);
        await Assert.That(all).Contains("Category: ApplicationStatus").And.Contains("Title: Clips")
            .And.Contains("Status: Active").And.Contains("ItemIsMenu: False").And.Contains("Menu: /MenuBar")
            .And.Contains("ToolTip: (, [], Clips, )")
            .And.Contains("IconPixmap: [(22, 22, 1936 bytes), (32, 32, 4096 bytes), (44, 44, 7744 bytes)");
    }

    [Test]
    public async Task APictureIsSentAlphaFirst()
    {
        using TrayDesktop desktop = Desktop();
        byte[] orange = [.. Enumerable.Repeat((byte[])[255, 128, 0, 255], 64 * 64).SelectMany(static pixel => pixel)];
        var app = new TrayApp { Photo = ImageSource.FromPixels(64, 64, orange) };
        using HeadlessHost host = Open(app, desktop);
        string item = desktop.WaitForItem(host, 1);
        desktop.Ask(host, item, "/StatusNotifierItem", Properties, "Get", Item, "IconPixmap");
        await Assert.That(desktop.LastBytes).IsEqualTo("255,255,128,0");
    }

    [Test]
    public async Task APictureStillLoadingIsShownOnceItHasLoaded()
    {
        using TrayDesktop desktop = Desktop();
        // A pipe: reading it waits for what this test writes.
        string file = Path.Combine(Path.GetTempPath(), $"cushtyui-tray-{Guid.NewGuid():N}.png");
        using (Process made = Process.Start("mkfifo", file))
        {
            made.WaitForExit();
        }

        try
        {
            var app = new TrayApp { Photo = ImageSource.Load(file) };
            using HeadlessHost host = Open(app, desktop);
            desktop.WaitForItem(host, 1);
            await Assert.That(app.Photo.State).IsEqualTo(ImageState.Loading);
            desktop.Signals(host);
            await File.WriteAllBytesAsync(file, OnePixel());
            app.Photo.Wait(TimeSpan.FromSeconds(10));
            await Assert.That(desktop.Signals(host)).IsEqualTo("NewIcon");
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static byte[] OnePixel()
    {
        string file = Path.GetTempFileName();
        ImageSource.FromPixels(1, 1, [255, 128, 0, 255]).SavePng(file);
        byte[] png = File.ReadAllBytes(file);
        File.Delete(file);
        return png;
    }

    [Test]
    public async Task AClickRunsTheCommandAndWithNoneTheDesktopIsToOpenTheMenu()
    {
        using TrayDesktop desktop = Desktop();
        var app = new TrayApp();
        using HeadlessHost host = Open(app, desktop);
        string item = desktop.WaitForItem(host, 1);
        desktop.Ask(host, item, "/StatusNotifierItem", Item, "Activate", 0, 0);
        host.Pump();
        await Assert.That(app.Did).IsEqualTo("Show");

        app.Clicks = false;
        app.RenderNow();
        host.Pump();
        string menuOnly = desktop.Ask(host, item, "/StatusNotifierItem", Properties, "Get", Item, "ItemIsMenu");
        await Assert.That(menuOnly).IsEqualTo("True");
        string answer = desktop.Ask(host, item, "/StatusNotifierItem", Item, "Activate", 0, 0);
        await Assert.That(answer).Contains("UnknownMethod");
    }

    [Test]
    public async Task ItsMenuIsReadAndChosenFrom()
    {
        using TrayDesktop desktop = Desktop();
        var app = new TrayApp { Sound = true };
        using HeadlessHost host = Open(app, desktop);
        string item = desktop.WaitForItem(host, 1);
        string layout = desktop.Ask(host, item, "/MenuBar", Menu, "GetLayout", 0, -1, Array.Empty<string>());
        await Assert.That(layout).Contains(
            "(0, [children-display: submenu], ["
            + "(1, [label: Clips, enabled: False], []), "
            + "(2, [label: Record], []), "
            + "(3, [label: Record sound, toggle-type: checkmark, toggle-state: 1], []), "
            + "(4, [label: Size, children-display: submenu], ["
            + "(7, [label: Small, toggle-type: radio, toggle-state: 1], []), "
            + "(8, [label: Large, toggle-type: radio, toggle-state: 0], [])]), "
            + "(5, [type: separator], []), "
            + "(6, [label: Quit], [])])");
        await Assert.That(app.SizesOpen).IsFalse();

        desktop.Ask(host, item, "/MenuBar", Menu, "Event", 3, "clicked", new Variant(0), 0u);
        host.Pump();
        await Assert.That(app.Sound).IsFalse();
        desktop.Ask(host, item, "/MenuBar", Menu, "Event", 8, "clicked", new Variant(0), 0u);
        host.Pump();
        await Assert.That(app.Did).IsEqualTo("Large");

        // The tick has gone, and the desktop has been told that something has.
        await Assert.That(desktop.Signals(host)).Contains("LayoutUpdated");
        string sound = desktop.Ask(host, item, "/MenuBar", Menu, "GetProperty", 3, "toggle-state");
        await Assert.That(sound).IsEqualTo("0");
        await Assert.That(desktop.Ask(host, item, "/MenuBar", Menu, "AboutToShow", 0)).IsEqualTo("False");
    }

    [Test]
    public async Task TheDesktopIsToldOnlyOfWhatChanged()
    {
        using TrayDesktop desktop = Desktop();
        var app = new TrayApp();
        using HeadlessHost host = Open(app, desktop);
        desktop.WaitForItem(host, 1);
        await Assert.That(desktop.Signals(host)).IsEqualTo("");
        app.Sound = true;
        app.RenderNow();
        await Assert.That(desktop.Signals(host)).IsEqualTo("LayoutUpdated");
        app.Name = "Another";
        app.RenderNow();
        await Assert.That(desktop.Signals(host)).IsEqualTo("NewTitle,NewToolTip");
        app.Picture = TrayApp.Dot;
        app.RenderNow();
        await Assert.That(desktop.Signals(host)).IsEqualTo("NewIcon");
    }

    [Test]
    public async Task AnIconIsToldToAWatcherThatComesLaterAndToANewOne()
    {
        using TrayDesktop desktop = Desktop(watcher: false);
        var app = new TrayApp();
        using HeadlessHost host = Open(app, desktop);
        host.Pump();
        await Assert.That(app.SeenTray).IsFalse();

        desktop.StartWatcher();
        desktop.WaitForItem(host, 1);
        await Assert.That(app.SeenTray).IsTrue();

        desktop.StopWatcher();
        desktop.PumpUntil(host, () => !app.SeenTray);
        await Assert.That(app.SeenTray).IsFalse();

        desktop.StartWatcher();
        desktop.WaitForItem(host, 2);
        await Assert.That(app.SeenTray).IsTrue();
    }

    [Test]
    public async Task AWatcherWithNothingToShowItsIconsIsNoTray()
    {
        using TrayDesktop desktop = Desktop();
        desktop.HasHost = false;
        var app = new TrayApp();
        using HeadlessHost host = Open(app, desktop);
        desktop.WaitForItem(host, 1);
        await Assert.That(app.SeenTray).IsFalse();
    }

    [Test]
    public async Task AnIconNoLongerDescribedLeavesTheBus()
    {
        using TrayDesktop desktop = Desktop();
        var app = new TrayApp { Two = true };
        using HeadlessHost host = Open(app, desktop);
        desktop.WaitForItem(host, 2);
        string first = desktop.Items[0], second = desktop.Items[1];
        app.Two = false;
        app.RenderNow();

        // The bus drops a name once it has read that its connection closed, which may be after it answers us.
        desktop.PumpUntil(host, () => !desktop.IsOnTheBus(host, second));
        await Assert.That(desktop.IsOnTheBus(host, first)).IsTrue();
    }

    // The new icon's connection takes the number of the one that closed, so the thread went on waiting on that: the
    // old icon stayed in the tray and the new one answered nothing.
    [Test]
    public async Task AnIconInPlaceOfAnotherAnswersAndTheOtherLeaves()
    {
        using TrayDesktop desktop = Desktop();
        var app = new TrayApp();
        using HeadlessHost host = Open(app, desktop);
        string first = desktop.WaitForItem(host, 1);
        await Task.Delay(100); // the thread is waiting on it
        (app.Hidden, app.Two) = (true, true);
        app.RenderNow();
        host.Pump();
        string second = desktop.WaitForItem(host, 2);
        string title = desktop.Ask(host, second, "/StatusNotifierItem", Properties, "Get", Item, "Title");
        await Assert.That(title).IsEqualTo("Level");
        await Assert.That(desktop.IsOnTheBus(host, first)).IsFalse();
    }

    // The app's loop asks after every batch, each frame of an animation too.
    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task AFrameWithNothingNewForTheTrayAllocatesNothingThere()
    {
        using TrayDesktop desktop = Desktop();
        var tray = new LinuxTray(static () => { }, desktop.Address);
        using var host = new HeadlessHost(new TrayApp(), new HeadlessOptions { Tray = tray, Render = false });
        desktop.WaitForItem(host, 1);
        tray.AfterCommit();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int frame = 0; frame < 100; frame++)
        {
            tray.AfterCommit();
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(allocated).IsEqualTo(0);
    }
}

/// <summary>A value passed as a D-Bus variant.</summary>
internal readonly record struct Variant(int Value);

/// <summary>
/// A session bus of the test's own (<c>dbus-daemon</c>), with a watcher of tray icons on it that notes each it is told
/// of, and a connection to ask them with as a panel would.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class TrayDesktop : IDisposable
{
    private const string BusName = "org.freedesktop.DBus", BusPath = "/org/freedesktop/DBus";

    private readonly Process _daemon;
    private readonly DBusConnection _panel;
    private readonly List<string> _items = [];
    private readonly List<string> _signals = [];
    private DBusConnection? _watcher;
    private Thread? _watching;

    public TrayDesktop(bool watcher)
    {
        var start = new ProcessStartInfo("dbus-daemon", "--session --nofork --print-address=1")
        {
            RedirectStandardOutput = true,
        };
        _daemon = Process.Start(start)!;
        Address = _daemon.StandardOutput.ReadLine()!;
        _panel = DBusConnection.Open(Address, out _)!;
        _panel.AddMatch("type='signal',interface='com.canonical.dbusmenu'");
        _panel.AddMatch("type='signal',interface='org.kde.StatusNotifierItem'");
        if (watcher)
        {
            StartWatcher();
        }
    }

    public string Address { get; }

    /// <summary>Whether something shows the watcher's icons.</summary>
    public volatile bool HasHost = true;

    /// <summary>The first pixel of the last picture an answer held.</summary>
    public string LastBytes { get; private set; } = "";

    /// <summary>The icons the watchers were told of, in turn.</summary>
    public List<string> Items
    {
        get
        {
            lock (_items)
            {
                return [.. _items];
            }
        }
    }

    public void StartWatcher()
    {
        DBusConnection bus = DBusConnection.Open(Address, out _)!;
        var watching = new Thread(() => Watch(bus)) { IsBackground = true, Name = "fake tray watcher" };
        var request = DBusMessage.MethodCall(BusName, BusPath, BusName, "RequestName");
        var writer = new DBusWriter();
        writer.Begin(request);
        writer.String(LinuxTray.Watcher);
        writer.UInt32(4);
        // Its name's change of owner reaches the app at once, whose question waits here for the thread.
        bus.Call(request, 3000, out _);
        (_watcher, _watching) = (bus, watching);
        watching.Start();
    }

    public void StopWatcher()
    {
        _stopped = true;
        _watching?.Join();
        _watcher?.Dispose();
        _stopped = false;
        _watching = null;
    }

    private volatile bool _stopped;

    private void Watch(DBusConnection bus)
    {
        var reader = new DBusReader();
        var writer = new DBusWriter();
        while (!_stopped && bus.IsConnected)
        {
            bus.Wait(10);
            bus.ReadAvailable();
            while (bus.TryTake(out DBusMessage message))
            {
                if (message.Kind != DBusMessageKind.MethodCall)
                {
                    continue;
                }

                var reply = DBusMessage.MethodReturn(message);
                writer.Begin(reply);
                reader.Begin(message);
                if (message.Member == "Get")
                {
                    writer.VariantBool(HasHost);
                }
                else if (message.Member == "RegisterStatusNotifierItem")
                {
                    lock (_items)
                    {
                        _items.Add(reader.String());
                    }
                }

                bus.Send(reply);
            }
        }
    }

    /// <summary>Runs the app until the watchers have been told of so many icons: the last of them.</summary>
    public string WaitForItem(HeadlessHost host, int count)
    {
        PumpUntil(host, () => Items.Count >= count);
        host.Pump();
        return Items is { } items && items.Count == count
            ? items[^1]
            : throw new InvalidOperationException($"{Items.Count} icons, not {count}");
    }

    public void PumpUntil(HeadlessHost host, Func<bool> done)
    {
        for (long start = Stopwatch.GetTimestamp(); !done();)
        {
            if (Stopwatch.GetElapsedTime(start).TotalSeconds > 10)
            {
                throw new TimeoutException("nothing came in 10 s");
            }

            host.Pump();
            Hear(10);
        }
    }

    /// <summary>The signals the icons have sent since the last call.</summary>
    public string Signals(HeadlessHost host)
    {
        host.Pump();
        while (Hear(100))
        {
            // two sent together can come apart
        }

        string signals = string.Join(",", _signals);
        _signals.Clear();
        return signals;
    }

    private bool Hear(int milliseconds)
    {
        bool came = _panel.Wait(milliseconds);
        _panel.ReadAvailable();
        while (_panel.TryTake(out DBusMessage message))
        {
            Note(message);
        }

        return came && _panel.IsConnected;
    }

    // The bus sends one of its own too, on giving the connection its name, which can come late.
    private void Note(DBusMessage message)
    {
        if (message.Interface != BusName)
        {
            _signals.Add(message.Member ?? "");
        }
    }

    public bool IsOnTheBus(HeadlessHost host, string name) =>
        !Ask(host, BusName, BusPath, BusName, "GetNameOwner", name).Contains("NameHasNoOwner");

    /// <summary>Calls a method while the app runs, and reads the answer out as text.</summary>
    public string Ask(
        HeadlessHost host, string to, string path, string interfaceName, string member, params object[] arguments)
    {
        var call = DBusMessage.MethodCall(to, path, interfaceName, member);
        var writer = new DBusWriter();
        writer.Begin(call);
        foreach (object argument in arguments)
        {
            Write(writer, argument);
        }

        uint serial = _panel.Send(call);
        for (long start = Stopwatch.GetTimestamp(); Stopwatch.GetElapsedTime(start).TotalSeconds < 10;)
        {
            host.Pump();
            _panel.Wait(10);
            _panel.ReadAvailable();
            while (_panel.TryTake(out DBusMessage message))
            {
                if (message.ReplySerial != serial)
                {
                    Note(message);
                    continue;
                }

                return message.Kind == DBusMessageKind.Error ? message.ErrorName! : Text(message);
            }
        }

        throw new TimeoutException($"{member} wasn't answered in 10 s");
    }

    private static void Write(DBusWriter writer, object argument)
    {
        switch (argument)
        {
            case int number:
                writer.Int32(number);
                break;
            case uint number:
                writer.UInt32(number);
                break;
            case string text:
                writer.String(text);
                break;
            case Variant variant:
                writer.VariantInt32(variant.Value);
                break;
            default:
                writer.EmptyArray("s");
                break;
        }
    }

    private string Text(DBusMessage message)
    {
        var reader = new DBusReader();
        reader.Begin(message);
        var text = new StringBuilder();
        WriteValues(reader, text, ", ");
        return text.ToString();
    }

    private void WriteValues(DBusReader reader, StringBuilder text, string between)
    {
        for (bool first = true; reader.Type != DBusType.Invalid; first = false)
        {
            text.Append(first ? "" : between);
            WriteValue(reader, text);
        }
    }

    private void WriteValue(DBusReader reader, StringBuilder text)
    {
        switch (reader.Type)
        {
            case DBusType.Array:
                reader.Enter();
                if (reader.Type == DBusType.Byte)
                {
                    WriteBytes(reader, text);
                }
                else
                {
                    text.Append('[');
                    WriteValues(reader, text, ", ");
                    text.Append(']');
                }

                reader.Leave();
                break;
            case DBusType.Struct:
                reader.Enter();
                text.Append('(');
                WriteValues(reader, text, ", ");
                text.Append(')');
                reader.Leave();
                break;
            case DBusType.DictEntry:
                reader.Enter();
                WriteValues(reader, text, ": ");
                reader.Leave();
                break;
            case DBusType.Variant:
                reader.Enter();
                WriteValue(reader, text);
                reader.Leave();
                break;
            case DBusType.Boolean:
                text.Append(reader.Bool());
                break;
            case DBusType.Int32:
                text.Append(reader.Int32());
                break;
            case DBusType.UInt32:
                text.Append(reader.UInt32());
                break;
            default:
                text.Append(reader.String());
                break;
        }
    }

    private void WriteBytes(DBusReader reader, StringBuilder text)
    {
        List<byte> bytes = [];
        while (reader.Type == DBusType.Byte)
        {
            bytes.Add(reader.Byte());
        }

        LastBytes = string.Join(",", bytes.Take(4));
        text.Append(bytes.Count).Append(" bytes");
    }

    public void Dispose()
    {
        StopWatcher();
        _panel.Dispose();
        _daemon.Kill();
        _daemon.Dispose();
    }
}
