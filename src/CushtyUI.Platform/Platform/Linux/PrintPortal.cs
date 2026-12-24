using CushtyUI.DesktopBus;
using Microsoft.Win32.SafeHandles;

namespace CushtyUI.Platform.Linux;

/// <summary>
/// A PDF printed through the desktop's print portal (<c>org.freedesktop.portal.Print</c>): PreparePrint shows the
/// desktop's own print dialog over the window, and its answer's token lets Print, the file passed as a descriptor,
/// print with what the person chose there. The call and the wait for its answer are on the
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

    /// <summary>Prints a PDF, named <paramref name="title"/> in the dialog and the queue, over the window
    /// <paramref name="parent"/> names ("" for none); waits as long as the dialog is open. The dialog is asked for
    /// first, so it opens at once: <paramref name="pdf"/> is called once the person chose to print, and waits for the
    /// file if it's still being made (null if it couldn't be). The session bus's portal by default; a test gives a
    /// bus of its own.</summary>
    public static Outcome Print(string parent, string title, Func<string?> pdf, out string? problem,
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

            // The dialog first: a desktop's portal (KDE's) prints only what a PreparePrint's token allows.
            var reader = new DBusReader();
            DBusMessage? prepared = Ask(bus, Prepare(parent, title, Token()), [], reader, out Outcome outcome,
                out problem);
            if (prepared == null)
            {
                return outcome;
            }

            uint? printToken = TokenOf(reader);
            if (printToken == null)
            {
                problem = "the print portal's dialog gave no token to print with";
                return Outcome.Failed;
            }

            if (pdf() is not { } path)
            {
                problem = "the page couldn't be made a PDF to print";
                return Outcome.Failed;
            }

            using SafeFileHandle file = File.OpenHandle(path);
            int fd = (int)file.DangerousGetHandle();
            Ask(bus, Call(parent, title, Token(), printToken), [fd], reader, out outcome, out problem);
            return outcome;
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or IOException
            or UnauthorizedAccessException)
        {
            problem = "print portal: " + error.Message;
            return Outcome.Failed;
        }
    }

    private static string Token() =>
        $"cushtyui{Environment.ProcessId}_print{Interlocked.Increment(ref s_requests)}";

    // Makes a request and waits for its Response, however long its dialog is open: the answer, with the reader at
    // its results (a{sv}), or null with the outcome when it wasn't a go-ahead.
    private static DBusMessage? Ask(DBusConnection bus, DBusMessage call, ReadOnlySpan<int> fds, DBusReader reader,
        out Outcome outcome, out string? problem)
    {
        DBusMessage? reply = bus.Call(call, fds, CallTimeoutMs, out problem);
        if (reply == null)
        {
            outcome = Outcome.Failed;
            return null;
        }

        reader.Begin(reply);
        string handle = reader.String();

        // What came in with the reply is looked at before waiting: the answer may already be among it.
        while (bus.IsConnected)
        {
            while (bus.TryTake(out DBusMessage message))
            {
                bool answer = message.Kind == DBusMessageKind.Signal && message.Interface == RequestInterface
                    && message.Member == "Response" && message.Path == handle;
                if (!answer)
                {
                    continue;
                }

                reader.Begin(message);
                uint code = reader.UInt32();
                outcome = OutcomeOf(code);
                if (outcome == Outcome.Failed)
                {
                    problem = $"the print portal ended {call.Member} (response {code})";
                }

                return outcome == Outcome.Printed ? message : null;
            }

            bus.Wait(-1);
            bus.ReadAvailable();
        }

        outcome = Outcome.Failed;
        problem = "the session bus closed before the print portal answered";
        return null;
    }

    // The token in a PreparePrint's results (a{sv}), the reader at them; null if there is none.
    internal static uint? TokenOf(DBusReader reader)
    {
        uint? token = null;
        reader.Enter();
        while (reader.Type != DBusType.Invalid)
        {
            reader.Enter();
            string key = reader.String();
            reader.Enter();
            if (key == "token" && reader.Type == DBusType.UInt32)
            {
                token = reader.UInt32();
            }

            reader.Leave();
            reader.Leave();
        }

        reader.Leave();
        return token;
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
    internal static DBusMessage Call(string parent, string title, string token, uint? printToken = null)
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
        if (printToken is { } printing)
        {
            writer.Open(DBusType.DictEntry);
            writer.String("token");
            writer.VariantUInt32(printing);
            writer.Close();
        }

        writer.Close();
        return call;
    }

    /// <summary>The PreparePrint call: the desktop's print dialog, with no settings or page set up beforehand, its
    /// answer carrying them and the token Print is then called with.</summary>
    internal static DBusMessage Prepare(string parent, string title, string token)
    {
        DBusMessage call = DBusMessage.MethodCall(PortalName, PortalPath, "org.freedesktop.portal.Print",
            "PreparePrint");
        var writer = new DBusWriter();
        writer.Begin(call);
        writer.String(parent);
        writer.String(title);
        writer.EmptyArray("{sv}");
        writer.EmptyArray("{sv}");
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
