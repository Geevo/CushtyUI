using System.Diagnostics;
using CushtyUI.DesktopBus;
using CushtyUI.Platform.Linux;
using Microsoft.Win32.SafeHandles;

namespace CushtyUI.Tests;

// A web page printed on Linux: the desktop's print portal shows its own dialog (PreparePrint), then prints the page's
// PDF with the token it gave; over a bus of the test's own, a portal that is cancelled in its dialog, or gives a
// token and reads the file it was passed.
public class LinuxPrintPortalTests
{
    [Test]
    public async Task PrintPassesThePdfAsTheFirstDescriptor()
    {
        DBusMessage call = PrintPortal.Call("x11:4a00007", "Receipt", "tok5");
        await Assert.That((call.Destination, call.Path, call.Interface, call.Member)).IsEqualTo(
            ("org.freedesktop.portal.Desktop", "/org/freedesktop/portal/desktop", "org.freedesktop.portal.Print",
                "Print"));
        await Assert.That(call.Signature).IsEqualTo("ssha{sv}");
        var reader = new DBusReader();
        reader.Begin(call);
        await Assert.That(reader.String()).IsEqualTo("x11:4a00007");
        await Assert.That(reader.String()).IsEqualTo("Receipt");
        await Assert.That(reader.UnixFd()).IsEqualTo(0u);
        var options = new List<string>();
        reader.Enter();
        while (reader.Type != DBusType.Invalid)
        {
            reader.Enter();
            string key = reader.String();
            reader.Enter();
            string value = reader.Type == DBusType.Boolean ? reader.Bool().ToString() : reader.String();
            options.Add($"{key}={value}");
            reader.Leave();
            reader.Leave();
        }

        reader.Leave();
        await Assert.That(string.Join(' ', options)).IsEqualTo("handle_token=tok5 modal=True");
    }

    [Test]
    public async Task TheDialogComesFirstAndItsTokenPrints()
    {
        DBusMessage prepare = PrintPortal.Prepare("wayland:abc", "Receipt", "tok7");
        await Assert.That((prepare.Member, prepare.Signature)).IsEqualTo(("PreparePrint", "ssa{sv}a{sv}a{sv}"));
        DBusMessage print = PrintPortal.Call("wayland:abc", "Receipt", "tok8", printToken: 41);
        var reader = new DBusReader();
        reader.Begin(print);
        _ = reader.String();
        _ = reader.String();
        _ = reader.UnixFd();
        await Assert.That(PrintPortal.TokenOf(reader)).IsEqualTo(41u);
    }

    [Test]
    public async Task TheAnswerSaysPrintedCancelledOrEnded()
    {
        await Assert.That(PrintPortal.OutcomeOf(0)).IsEqualTo(PrintPortal.Outcome.Printed);
        await Assert.That(PrintPortal.OutcomeOf(1)).IsEqualTo(PrintPortal.Outcome.Cancelled);
        await Assert.That(PrintPortal.OutcomeOf(2)).IsEqualTo(PrintPortal.Outcome.Failed);
    }

    [Test]
    public async Task AMessageWithDescriptorsSaysHowManyInItsHeader()
    {
        DBusMessage call = PrintPortal.Call("", "Page", "tok6");
        DBusConnection connection = DBusConnection.Unconnected();
        byte[] without = connection.ToBytes(call, 3);
        byte[] with = connection.ToBytes(call, 3, fds: 1);
        byte[] field = [9, 1, (byte)'u', 0, 1, 0, 0, 0]; // UNIX_FDS, as a variant holding a uint32 of 1
        await Assert.That(without.AsSpan().IndexOf(field)).IsEqualTo(-1);
        await Assert.That(with.AsSpan().IndexOf(field)).IsGreaterThan(0);
        await Assert.That(with.Length).IsEqualTo(without.Length + 8);
    }

    [Test]
    [Arguments(0u)]
    [Arguments(1u)]
    public async Task ThePortalReadsTheFileItWasPassed(uint response)
    {
        using FakePrintPortal? portal = FakePrintPortal.Start(response);
        if (portal == null)
        {
            Skip.Test("needs dbus-daemon on Linux");
            return;
        }

        string pdf = Path.Combine(Path.GetTempPath(), $"cushtyui-print-test-{Environment.ProcessId}-{response}.pdf");
        File.WriteAllText(pdf, "%PDF-1.4 a page");
        try
        {
            PrintPortal.Outcome outcome = await Task.Run(() =>
                    PrintPortal.Print("x11:7", "Invoice", () => pdf, out _, portal.Address))
                .WaitAsync(TimeSpan.FromSeconds(10));
            await Assert.That(outcome).IsEqualTo(PrintPortal.OutcomeOf(response));
            await Assert.That((portal.Parent, portal.Title)).IsEqualTo(("x11:7", "Invoice"));
            string? read = response == 0 ? "%PDF-1.4 a page" : null;
            uint? token = response == 0 ? FakePrintPortal.Token : null;
            await Assert.That((portal.Read, portal.TokenPrinted)).IsEqualTo((read, token));
        }
        finally
        {
            File.Delete(pdf);
        }
    }

    // A bus of its own (dbus-daemon) with the portal's name owned: PreparePrint is answered with a request path and
    // then its Response (with a token unless cancelled), Print the same, the file passed with it read.
    private sealed class FakePrintPortal : IDisposable
    {
        private readonly Process _daemon;
        private readonly DBusConnection _bus;
        private readonly uint _response;
        private readonly Thread _thread;
        private volatile bool _stopped;

        public string Address { get; }

        public string? Parent { get; private set; }

        public string? Title { get; private set; }

        public string? Read { get; private set; }

        public uint? TokenPrinted { get; private set; }

        public const uint Token = 41;

        private FakePrintPortal(Process daemon, string address, DBusConnection bus, uint response)
        {
            (_daemon, Address, _bus, _response) = (daemon, address, bus, response);
            _thread = new Thread(Serve) { IsBackground = true, Name = "fake print portal" };
            _thread.Start();
        }

        public static FakePrintPortal? Start(uint response)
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
            DBusConnection? bus = string.IsNullOrEmpty(address) ? null : DBusConnection.Open(address, out _,
                unixFds: true);
            if (bus == null || !bus.PassesFds || !OwnsThePortalsName(bus))
            {
                bus?.Dispose();
                daemon.Kill();
                daemon.Dispose();
                return null;
            }

            return new FakePrintPortal(daemon, address!, bus, response);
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
            if (reply == null)
            {
                return false;
            }

            var reader = new DBusReader();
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
                    bool prepare = message.Member == "PreparePrint";
                    if (message.Kind != DBusMessageKind.MethodCall || (!prepare && message.Member != "Print"))
                    {
                        continue;
                    }

                    reader.Begin(message);
                    Parent = reader.String();
                    Title = reader.String();
                    if (!prepare)
                    {
                        _ = reader.UnixFd();
                        TokenPrinted = TokenOf(reader);
                        if (_bus.TryTakeFd(out int fd))
                        {
                            using var file = new FileStream(new SafeFileHandle(fd, ownsHandle: true), FileAccess.Read);
                            using var text = new StreamReader(file);
                            Read = text.ReadToEnd();
                        }
                    }

                    string path = $"/org/freedesktop/portal/desktop/request/fake/{message.Member}";
                    DBusMessage reply = DBusMessage.MethodReturn(message);
                    writer.Begin(reply);
                    writer.ObjectPath(path);
                    _bus.Send(reply);
                    DBusMessage answer = DBusMessage.Signal(path, "org.freedesktop.portal.Request", "Response");
                    writer.Begin(answer);
                    writer.UInt32(_response);
                    writer.Open(DBusType.Array, "{sv}");
                    if (prepare && _response == 0)
                    {
                        writer.Open(DBusType.DictEntry);
                        writer.String("token");
                        writer.VariantUInt32(Token);
                        writer.Close();
                    }

                    writer.Close();
                    _bus.Send(answer);
                }
            }
        }

        // The token among Print's options, the reader at them.
        private static uint? TokenOf(DBusReader reader)
        {
            uint? token = null;
            reader.Enter();
            while (reader.Type != DBusType.Invalid)
            {
                reader.Enter();
                string key = reader.String();
                reader.Enter();
                if (key == "token")
                {
                    token = reader.UInt32();
                }
                else if (reader.Type == DBusType.Boolean)
                {
                    _ = reader.Bool();
                }
                else
                {
                    _ = reader.String();
                }

                reader.Leave();
                reader.Leave();
            }

            reader.Leave();
            return token;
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
