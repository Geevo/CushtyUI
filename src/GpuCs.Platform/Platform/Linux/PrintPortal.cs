using GpuCs.DesktopBus;
using Microsoft.Win32.SafeHandles;

namespace GpuCs.Platform.Linux;

/// <summary>
/// A PDF printed through the desktop's print portal (<c>org.freedesktop.portal.Print</c>): its Print call with the
/// file passed as a descriptor and no token from a PreparePrint before it, so the desktop shows its own print dialog
/// over the window, then prints with what the person chose there. The call and the wait for its answer are on the
/// caller's thread, on a connection of their own.
/// </summary>
internal static class PrintPortal
{
    private const string PortalName = "org.freedesktop.portal.Desktop";
    private const string PortalPath = "/org/freedesktop/portal/desktop";
    private const string RequestInterface = "org.freedesktop.portal.Request";
    private const int CallTimeoutMs = 5000;

    /// <summary>How a print ended, as the portal's answer says: printed, cancelled in the dialog, or not at all.
    /// </summary>
    internal enum Outcome
    {
        Printed,
        Cancelled,
        Failed,
    }

    private static int s_requests;

    /// <summary>Prints the PDF at <paramref name="path"/>, named <paramref name="title"/> in the dialog and the queue,
    /// over the window <paramref name="parent"/> names ("" for none); waits as long as the dialog is open. The
    /// session bus's portal by default; a test gives a bus of its own.</summary>
    public static Outcome Print(string parent, string title, string path, out string? problem,
        string? busAddress = null)
    {
        string? address = busAddress ?? DBusConnection.SessionAddress;
        if (address == null)
        {
            problem = "no session bus for the print portal";
            return Outcome.Failed;
        }

        try
        {
            using DBusConnection? bus = DBusConnection.Open(address, out problem, unixFds: true);
            if (bus == null)
            {
                return Outcome.Failed;
            }

            if (!bus.AddMatch($"type='signal',interface='{RequestInterface}',member='Response'"))
            {
                problem = "the session bus refused to pass on the portal's answer";
                return Outcome.Failed;
            }

            string token = $"gpucs{Environment.ProcessId}_print{Interlocked.Increment(ref s_requests)}";
            using SafeFileHandle file = File.OpenHandle(path);
            int fd = (int)file.DangerousGetHandle();
            DBusMessage? reply = bus.Call(Call(parent, title, token), [fd], CallTimeoutMs, out problem);
            if (reply == null)
            {
                return Outcome.Failed;
            }

            var reader = new DBusReader();
            reader.Begin(reply);
            string handle = reader.String();
            while (bus.IsConnected)
            {
                bus.Wait(-1);
                bus.ReadAvailable();
                while (bus.TryTake(out DBusMessage message))
                {
                    bool answer = message.Kind == DBusMessageKind.Signal && message.Interface == RequestInterface
                        && message.Member == "Response" && message.Path == handle;
                    if (answer)
                    {
                        reader.Begin(message);
                        return OutcomeOf(reader.UInt32());
                    }
                }
            }

            problem = "the session bus closed before the print portal answered";
            return Outcome.Failed;
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or IOException
            or UnauthorizedAccessException)
        {
            problem = "print portal: " + error.Message;
            return Outcome.Failed;
        }
    }

    /// <summary>The portal's response code as an outcome: 0 printed, 1 cancelled, anything else ended.</summary>
    internal static Outcome OutcomeOf(uint code) => code switch
    {
        0 => Outcome.Printed,
        1 => Outcome.Cancelled,
        _ => Outcome.Failed,
    };

    /// <summary>The Print call: the parent window, the title, the file as the first descriptor passed, and the
    /// options a{sv}: the request's token and modal.</summary>
    internal static DBusMessage Call(string parent, string title, string token)
    {
        DBusMessage call = DBusMessage.MethodCall(PortalName, PortalPath, "org.freedesktop.portal.Print", "Print");
        var writer = new DBusWriter();
        writer.Begin(call);
        writer.String(parent);
        writer.String(title);
        writer.UnixFd(0);
        writer.Open(DBusType.Array, "{sv}");
        writer.Open(DBusType.DictEntry);
        writer.String("handle_token");
        writer.VariantString(token);
        writer.Close();
        writer.Open(DBusType.DictEntry);
        writer.String("modal");
        writer.VariantBool(true);
        writer.Close();
        writer.Close();
        return call;
    }
}
