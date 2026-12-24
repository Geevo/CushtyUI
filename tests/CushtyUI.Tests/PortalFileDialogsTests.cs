using System.Diagnostics;
using CushtyUI.DesktopBus;
using CushtyUI.Platform;
using CushtyUI.Platform.Portal;

namespace CushtyUI.Tests;

// File dialogs in CushtyUI's own Wayland window come from the desktop's portal (org.freedesktop.portal.FileChooser):
// the call it is asked with, the answer read back, and the two over a bus of the test's own with a portal that picks
// a file or is cancelled. Opening KDE's real dialog in a real window was tried by hand.
public class PortalFileDialogsTests
{
    private static readonly FileFilter[] Images = [new("Images", "png;*.jpg"), new("Everything", "*")];

    [Test]
    public async Task OpenAsksForFilesWithTheFiltersAsGlobsOverTheWindow()
    {
        var dialog = new FileDialog
        {
            Kind = FileDialogKind.Open,
            AllowMany = true,
            Filters = Images,
            Location = "/tmp",
        };
        DBusMessage call = PortalFileDialogs.Call(dialog, "wayland:abc", "tok1");
        await Assert.That((call.Destination, call.Path, call.Interface, call.Member)).IsEqualTo(
            ("org.freedesktop.portal.Desktop", "/org/freedesktop/portal/desktop", "org.freedesktop.portal.FileChooser",
                "OpenFile"));
        await Assert.That(call.Signature).IsEqualTo("ssa{sv}");
        Dictionary<string, string> options = Options(call, out string parent, out string title);
        await Assert.That((parent, title)).IsEqualTo(("wayland:abc", "Open"));
        await Assert.That(options["handle_token"]).IsEqualTo("tok1");
        await Assert.That(options["modal"]).IsEqualTo("True");
        await Assert.That(options["multiple"]).IsEqualTo("True");
        await Assert.That(options["directory"]).IsEqualTo("False");
        await Assert.That(options["filters"]).IsEqualTo("Images: *.png *.jpg | Everything: *");
        await Assert.That(options["current_folder"]).IsEqualTo("/tmp\0");
    }

    [Test]
    public async Task AFolderIsAskedForAsADirectoryWithNoFilters()
    {
        var dialog = new FileDialog { Kind = FileDialogKind.Folder, Title = "Pick", Filters = Images };
        DBusMessage call = PortalFileDialogs.Call(dialog, "", "tok2");
        Dictionary<string, string> options = Options(call, out string parent, out string title);
        await Assert.That((call.Member, parent, title)).IsEqualTo(("OpenFile", "", "Pick"));
        await Assert.That(options["directory"]).IsEqualTo("True");
        await Assert.That(options.ContainsKey("filters")).IsFalse();
    }

    [Test]
    public async Task SaveStartsInItsFolderWithTheNameSuggested()
    {
        var dialog = new FileDialog { Kind = FileDialogKind.Save, Location = "/tmp", FileName = "report.txt" };
        DBusMessage call = PortalFileDialogs.Call(dialog, "", "tok3");
        Dictionary<string, string> options = Options(call, out _, out _);
        await Assert.That(call.Member).IsEqualTo("SaveFile");
        await Assert.That(options["current_name"]).IsEqualTo("report.txt");
        await Assert.That(options["current_folder"]).IsEqualTo("/tmp\0");
        await Assert.That(options.ContainsKey("multiple")).IsFalse();
    }

    [Test]
    public async Task ANameIsSuggestedWithNoFolderGiven()
    {
        var dialog = new FileDialog { Kind = FileDialogKind.Save, FileName = "report.txt" };
        Dictionary<string, string> options = Options(PortalFileDialogs.Call(dialog, "", "tok4"), out _, out _);
        await Assert.That(options["current_name"]).IsEqualTo("report.txt");
        await Assert.That(options.ContainsKey("current_folder")).IsFalse();
    }

    [Test]
    public async Task TheRequestIsAtThePathThePortalMakesFromTheCallersName()
    {
        await Assert.That(PortalFileDialogs.RequestPath(":1.42", "tok"))
            .IsEqualTo("/org/freedesktop/portal/desktop/request/1_42/tok");
    }

    [Test]
    public async Task AnAnswerGivesThePathsAndTheFilterChosen()
    {
        DBusMessage response = Response(0, ["file:///home/me/a%20b.png", "file:///home/me/c.jpg"], "Images");
        FileDialogResult result = PortalFileDialogs.Answer(response, 7, Images);
        await Assert.That(result.Id).IsEqualTo(7);
        await Assert.That(string.Join('|', result.Paths)).IsEqualTo("/home/me/a b.png|/home/me/c.jpg");
        await Assert.That(result.Filter).IsEqualTo(0);
        await Assert.That(result.Cancelled).IsFalse();
        await Assert.That(result.Error).IsNull();
    }

    [Test]
    public async Task ACancelledDialogIsCancelledAndAnEndedOneAnError()
    {
        FileDialogResult cancelled = PortalFileDialogs.Answer(Response(1, [], null), 3, Images);
        await Assert.That(cancelled.Cancelled).IsTrue();
        FileDialogResult ended = PortalFileDialogs.Answer(Response(2, [], null), 3, Images);
        await Assert.That(ended.Cancelled).IsFalse();
        await Assert.That(ended.Error).IsNotNull();
    }

    // Shown through a portal of the test's own: the dialog's call goes out on a thread of its own and its answer, the
    // request's Response signal, comes back as the result.
    [Test]
    [Arguments(0u, false)]
    [Arguments(1u, false)]
    [Arguments(0u, true)] // the answer is here before the call's reply, so nothing more comes to wait for
    [Arguments(1u, true)]
    public async Task ADialogShownIsAnsweredByThePortal(uint response, bool answersFirst)
    {
        using FakeFileChooser? portal = FakeFileChooser.Start(response, "file:///srv/picked.txt", answersFirst);
        if (portal == null)
        {
            Skip.Test("needs dbus-daemon");
            return;
        }

        var dialogs = new PortalFileDialogs(() => "wayland:parent", portal.Address);
        var answered = new TaskCompletionSource<FileDialogResult>();
        dialogs.Show(new FileDialog { Kind = FileDialogKind.Open }, 5, answered.SetResult);
        FileDialogResult result = await answered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.That(portal.Parent).IsEqualTo("wayland:parent");
        await Assert.That(result.Id).IsEqualTo(5);
        await Assert.That(result.Cancelled).IsEqualTo(response == 1);
        await Assert.That(result.Path).IsEqualTo(response == 1 ? null : "/srv/picked.txt");
    }

    // The call's parent, title and options, each value written out as text.
    private static Dictionary<string, string> Options(DBusMessage call, out string parent, out string title)
    {
        var reader = new DBusReader();
        reader.Begin(call);
        parent = reader.String();
        title = reader.String();
        var options = new Dictionary<string, string>();
        reader.Enter();
        while (reader.Type != DBusType.Invalid)
        {
            reader.Enter();
            string key = reader.String();
            reader.Enter();
            options[key] = Text(reader);
            reader.Leave();
            reader.Leave();
        }

        reader.Leave();
        return options;
    }

    private static string Text(DBusReader reader)
    {
        switch (reader.Type)
        {
            case DBusType.Boolean:
                return reader.Bool().ToString();
            case DBusType.String:
                return reader.String();
            case DBusType.Array:
                {
                    var parts = new List<string>();
                    var bytes = new List<byte>();
                    reader.Enter();
                    while (reader.Type != DBusType.Invalid)
                    {
                        if (reader.Type == DBusType.Byte)
                        {
                            bytes.Add(reader.Byte());
                            continue;
                        }

                        reader.Enter(); // (sa(us))
                        string name = reader.String();
                        var globs = new List<string>();
                        reader.Enter();
                        while (reader.Type != DBusType.Invalid)
                        {
                            reader.Enter();
                            _ = reader.UInt32();
                            globs.Add(reader.String());
                            reader.Leave();
                        }

                        reader.Leave();
                        reader.Leave();
                        parts.Add($"{name}: {string.Join(' ', globs)}");
                    }

                    reader.Leave();
                    string folder = System.Text.Encoding.UTF8.GetString([.. bytes]);
                    return bytes.Count > 0 ? folder : string.Join(" | ", parts);
                }

            default:
                return "?";
        }
    }

    private static DBusMessage Response(uint code, string[] uris, string? filter)
    {
        DBusMessage signal = DBusMessage.Signal(
            "/org/freedesktop/portal/desktop/request/1_1/t", "org.freedesktop.portal.Request", "Response");
        WriteResponse(new DBusWriter(), signal, code, uris, filter);
        return signal;
    }

    private static void WriteResponse(DBusWriter writer, DBusMessage signal, uint code, string[] uris, string? filter)
    {
        writer.Begin(signal);
        writer.UInt32(code);
        writer.Open(DBusType.Array, "{sv}");
        if (uris.Length > 0)
        {
            writer.Open(DBusType.DictEntry);
            writer.String("uris");
            writer.Open(DBusType.Variant, "as");
            writer.Open(DBusType.Array, "s");
            foreach (string uri in uris)
            {
                writer.String(uri);
            }

            writer.Close();
            writer.Close();
            writer.Close();
        }

        if (filter != null)
        {
            writer.Open(DBusType.DictEntry);
            writer.String("current_filter");
            writer.Open(DBusType.Variant, "(sa(us))");
            writer.Open(DBusType.Struct);
            writer.String(filter);
            writer.EmptyArray("(us)");
            writer.Close();
            writer.Close();
            writer.Close();
        }

        writer.Close();
    }

    /// <summary>
    /// A session bus of the test's own (<c>dbus-daemon</c>) with an <c>org.freedesktop.portal.Desktop</c> whose
    /// FileChooser answers each call with a request path and that request's Response, after it or before: picked or
    /// cancelled.
    /// </summary>
    private sealed class FakeFileChooser : IDisposable
    {
        private readonly Process _daemon;
        private readonly DBusConnection _bus;
        private readonly uint _response;
        private readonly string _uri;
        private readonly bool _answersFirst;
        private readonly Thread _thread;
        private volatile bool _stopped;

        public string Address { get; }
        public string? Parent { get; private set; }

        private FakeFileChooser(
            Process daemon, string address, DBusConnection bus, uint response, string uri, bool answersFirst)
        {
            (_daemon, Address, _bus) = (daemon, address, bus);
            (_response, _uri, _answersFirst) = (response, uri, answersFirst);
            _thread = new Thread(Serve) { IsBackground = true, Name = "fake file chooser" };
            _thread.Start();
        }

        public static FakeFileChooser? Start(uint response, string uri, bool answersFirst)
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

            return new FakeFileChooser(daemon, address!, bus, response, uri, answersFirst);
        }

        private static bool OwnsThePortalsName(DBusConnection bus)
        {
            const uint DoNotQueue = 4, PrimaryOwner = 1;
            DBusMessage request = DBusMessage.MethodCall(
                "org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "RequestName");
            var writer = new DBusWriter();
            writer.Begin(request);
            writer.String("org.freedesktop.portal.Desktop");
            writer.UInt32(DoNotQueue);
            DBusMessage? reply = bus.Call(request, 3000, out _);
            var reader = new DBusReader();
            if (reply == null)
            {
                return false;
            }

            reader.Begin(reply);
            return reader.Type == DBusType.UInt32 && reader.UInt32() == PrimaryOwner;
        }

        private void Serve()
        {
            var reader = new DBusReader();
            var writer = new DBusWriter();
            while (!_stopped && _bus.IsConnected)
            {
                _bus.Wait(10);
                _bus.ReadAvailable();
                while (_bus.TryTake(out DBusMessage message))
                {
                    if (message.Kind != DBusMessageKind.MethodCall || message.Member != "OpenFile")
                    {
                        continue;
                    }

                    reader.Begin(message);
                    Parent = reader.String();
                    _ = reader.String();
                    string token = TokenOf(reader);
                    string path = PortalFileDialogs.RequestPath(message.Sender ?? "", token);
                    DBusMessage reply = DBusMessage.MethodReturn(message);
                    writer.Begin(reply);
                    writer.ObjectPath(path);
                    DBusMessage response = DBusMessage.Signal(path, "org.freedesktop.portal.Request", "Response");
                    WriteResponse(writer, response, _response, _response == 0 ? [_uri] : [], null);
                    _bus.Send(_answersFirst ? response : reply);
                    _bus.Send(_answersFirst ? reply : response);
                }
            }
        }

        private static string TokenOf(DBusReader reader)
        {
            reader.Enter();
            while (reader.Type != DBusType.Invalid)
            {
                reader.Enter();
                string key = reader.String();
                reader.Enter();
                string? value = key == "handle_token" ? reader.String() : null;
                reader.Leave();
                reader.Leave();
                if (value != null)
                {
                    return value;
                }
            }

            return "";
        }

        public void Dispose()
        {
            _stopped = true;
            _thread.Join(1000);
            _bus.Dispose();
            _daemon.Kill();
            _daemon.Dispose();
        }
    }
}
