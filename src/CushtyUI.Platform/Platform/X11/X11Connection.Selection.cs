using System.Diagnostics;
using System.Text;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.X11;

/// <summary>
/// The clipboard (CLIPBOARD) and the primary selection (PRIMARY), both X11 selections: what this app copies is kept
/// here and written into the property of whoever asks; what another app holds is asked for and read from ours,
/// whole or in pieces (INCR).
/// </summary>
internal static unsafe partial class X11Connection
{
    private static uint s_selectionWindow; // an unmapped window that owns the app's selections and reads others'
    private const string PngType = "image/png";
    private static readonly Dictionary<uint, Held> Owned = [];
    private static uint s_png; // the atom of PngType, asked for as the first picture is copied

    // What this app has copied: text, with HTML beside it unless empty, or a picture as a PNG.
    private readonly record struct Held(string Text, string Html, byte[]? Png);

    private static uint SelectionWindow
    {
        get
        {
            if (s_selectionWindow == 0)
            {
                s_selectionWindow = Xcb.xcb_generate_id(Connection);
                uint events = PropertyChangeMask;
                const ushort InputOnly = 2;
                Xcb.xcb_create_window(
                    Connection, 0, s_selectionWindow, Root, 0, 0, 1, 1, 0, InputOnly, 0, EventMaskAttribute, &events);
            }

            return s_selectionWindow;
        }
    }

    /// <summary>Takes a selection (the clipboard or the primary) with text, and HTML beside it unless empty, or with
    /// a picture as a PNG. False with no connection to take it on.</summary>
    public static bool SetSelection(
        uint selection, ReadOnlySpan<char> text, ReadOnlySpan<char> html, byte[]? png = null)
    {
        if (Connection == 0)
        {
            return false;
        }

        if (png != null && s_png == 0)
        {
            s_png = X11Atoms.InternAll(Connection, [PngType])[0];
        }

        Owned[selection] = new Held(text.ToString(), html.ToString(), png);
        Xcb.xcb_set_selection_owner(Connection, SelectionWindow, selection, LastTime);
        Xcb.xcb_flush(Connection);
        return true;
    }

    private static void OnSelectionClear(byte* xEvent)
    {
        const int SelectionField = 12;
        Owned.Remove(Xcb.U32(xEvent, SelectionField)); // another app's copy replaced ours
    }

    // Another app asks for what we hold, as one of the types we offer: written into its property, then told.
    private static void OnSelectionRequest(byte* xEvent)
    {
        const int TimeField = 4, RequestorField = 12, SelectionField = 16, TargetField = 20, PropertyField = 24;
        uint requestor = Xcb.U32(xEvent, RequestorField), selection = Xcb.U32(xEvent, SelectionField);
        uint target = Xcb.U32(xEvent, TargetField), property = Xcb.U32(xEvent, PropertyField);
        if (property == 0)
        {
            property = target; // an old client's way of asking
        }

        if (!Owned.TryGetValue(selection, out Held held) || !Answer(requestor, property, target, held))
        {
            property = 0; // refused
        }

        byte* notify = stackalloc byte[32];
        new Span<byte>(notify, 32).Clear();
        notify[0] = SelectionNotify;
        *(uint*)(notify + 4) = Xcb.U32(xEvent, TimeField);
        *(uint*)(notify + 8) = requestor;
        *(uint*)(notify + 12) = selection;
        *(uint*)(notify + 16) = target;
        *(uint*)(notify + 20) = property;
        Xcb.xcb_send_event(Connection, 0, requestor, 0, notify);
        Xcb.xcb_flush(Connection);
    }

    private static bool Answer(uint requestor, uint property, uint target, Held held)
    {
        (string text, string html, byte[]? png) = held;
        if (png != null)
        {
            if (target == X11Atoms.Targets)
            {
                SetProperty(requestor, property, X11Atoms.Atom, [X11Atoms.Targets, s_png]);
                return true;
            }

            if (target != s_png)
            {
                return false;
            }

            WriteBytes(requestor, property, target, png);
            return true;
        }

        if (target == X11Atoms.Targets)
        {
            List<uint> targets =
            [
                X11Atoms.Targets, X11Atoms.Utf8String, X11Atoms.TextPlainUtf8, X11Atoms.TextPlain, X11Atoms.String,
            ];
            if (html.Length > 0)
            {
                targets.Add(X11Atoms.TextHtml);
            }

            SetProperty(requestor, property, X11Atoms.Atom, [.. targets]);
            return true;
        }

        byte[] bytes;
        if (target == X11Atoms.TextHtml && html.Length > 0)
        {
            bytes = Encoding.UTF8.GetBytes(html);
        }
        else if (target == X11Atoms.String)
        {
            bytes = Encoding.Latin1.GetBytes(text); // STRING is Latin-1
        }
        else if (target == X11Atoms.Utf8String || target == X11Atoms.TextPlainUtf8 || target == X11Atoms.TextPlain)
        {
            bytes = Encoding.UTF8.GetBytes(text);
        }
        else
        {
            return false;
        }

        WriteBytes(requestor, property, target, bytes);
        return true;
    }

    // A property of any length: past the server's largest request, the rest is appended in pieces that fit.
    private static void WriteBytes(uint window, uint property, uint type, byte[] bytes)
    {
        const byte Replace = 0, Append = 2, Format8 = 8;
        int piece = (int)Math.Max(4096, (Xcb.xcb_get_maximum_request_length(Connection) * 4) - 64);
        fixed (byte* data = bytes)
        {
            Xcb.xcb_change_property(
                Connection, Replace, window, property, type, Format8, (uint)Math.Min(piece, bytes.Length), data);
            for (int written = piece; written < bytes.Length; written += piece)
            {
                uint length = (uint)Math.Min(piece, bytes.Length - written);
                Xcb.xcb_change_property(Connection, Append, window, property, type, Format8, length, data + written);
            }
        }
    }

    /// <summary>A selection's text (or HTML) into <paramref name="buffer"/>; 0 when it has none.</summary>
    public static int GetSelection(uint selection, ref char[] buffer, bool html)
    {
        if (Connection == 0)
        {
            return 0;
        }

        string text;
        if (Owned.TryGetValue(selection, out Held held))
        {
            text = html ? held.Html : held.Text; // ours: the server would ask us, and we'd wait on ourselves
        }
        else
        {
            uint[] targets = html
                ? [X11Atoms.TextHtml]
                : [X11Atoms.Utf8String, X11Atoms.TextPlainUtf8, X11Atoms.String];
            text = "";
            foreach (uint target in targets)
            {
                if (Convert(selection, target) is { } bytes)
                {
                    Encoding encoding = target == X11Atoms.String ? Encoding.Latin1 : Encoding.UTF8;
                    text = encoding.GetString(bytes);
                    break;
                }
            }
        }

        if (buffer.Length < text.Length)
        {
            buffer = new char[Math.Max(buffer.Length * 2, text.Length)];
        }

        text.CopyTo(buffer);
        return text.Length;
    }

    /// <summary>What another app holds as the clipboard in the first of these types it has, or null.</summary>
    public static byte[]? GetClipboardData(params string[] types)
    {
        if (Connection == 0)
        {
            return null;
        }

        if (Owned.TryGetValue(X11Atoms.Clipboard, out Held held))
        {
            return types.Contains(PngType) ? held.Png : null;
        }

        foreach (uint type in X11Atoms.InternAll(Connection, types))
        {
            if (Convert(X11Atoms.Clipboard, type) is { Length: > 0 } data)
            {
                return data;
            }
        }

        return null;
    }

    // Asks the selection's owner for it as this type and waits (up to a second) for the answer, handling the other
    // events that come meanwhile; null where it's refused or doesn't come.
    private static byte[]? Convert(uint selection, uint target)
    {
        uint window = SelectionWindow;
        Xcb.xcb_delete_property(Connection, window, X11Atoms.Selection);
        Xcb.xcb_convert_selection(Connection, window, selection, target, X11Atoms.Selection, LastTime);
        Xcb.xcb_flush(Connection);
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
        byte* answer = WaitFor(deadline, window, piece: false);
        if (answer == null)
        {
            return null;
        }

        const int PropertyField = 20;
        bool refused = Xcb.U32(answer, PropertyField) == 0;
        Libc.free(answer);
        if (refused)
        {
            return null;
        }

        (uint type, byte[] value) = ReadTyped(window, X11Atoms.Selection);
        return type == X11Atoms.Incr ? ReadIncrementally(window, deadline) : value;
    }

    // An answer too large for one property comes in pieces: each a new value of the property, read and deleted, until
    // an empty one ends it.
    private static byte[]? ReadIncrementally(uint window, long deadline)
    {
        var read = new List<byte>();
        while (true)
        {
            deadline = Math.Max(deadline, Stopwatch.GetTimestamp() + Stopwatch.Frequency);
            byte* change = WaitFor(deadline, window, piece: true);
            if (change == null)
            {
                return null;
            }

            Libc.free(change);
            (_, byte[] piece) = ReadTyped(window, X11Atoms.Selection);
            if (piece.Length == 0)
            {
                return [.. read];
            }

            read.AddRange(piece);
        }
    }

    // A property's type and value, deleted as it is read (which, in an INCR transfer, asks for the next piece).
    private static (uint Type, byte[] Value) ReadTyped(uint window, uint property)
    {
        const uint AnyType = 0, Longs = 1 << 22;
        byte* reply = Xcb.xcb_get_property_reply(
            Connection, Xcb.xcb_get_property(Connection, 1, window, property, AnyType, 0, Longs), null);
        if (reply == null)
        {
            return (0, []);
        }

        const int TypeField = 8;
        uint type = Xcb.U32(reply, TypeField);
        int length = Xcb.xcb_get_property_value_length(reply);
        byte[] value = new ReadOnlySpan<byte>(Xcb.xcb_get_property_value(reply), length).ToArray();
        Libc.free(reply);
        Xcb.xcb_flush(Connection);
        return (type, value);
    }

    // The selection's answer to our window (piece: the next piece of an INCR answer, a new value of its property),
    // waiting until the deadline; every other event is handled as it would be anyway.
    private static byte* WaitFor(long deadline, uint window, bool piece)
    {
        while (Stopwatch.GetTimestamp() < deadline)
        {
            byte* xEvent = NextEvent();
            if (xEvent == null)
            {
                PollFd poll = new() { Fd = s_fd, Events = Libc.PollIn };
                Libc.poll(&poll, 1, 20);
                continue;
            }

            if (piece ? IsNewPiece(xEvent, window) : IsAnswer(xEvent, window))
            {
                return xEvent;
            }

            try
            {
                Handle(xEvent);
            }
            finally
            {
                Libc.free(xEvent);
            }
        }

        return null;
    }

    private static bool IsAnswer(byte* xEvent, uint window)
    {
        const int RequestorField = 8;
        return (xEvent[0] & 0x7F) == SelectionNotify && Xcb.U32(xEvent, RequestorField) == window;
    }

    private static bool IsNewPiece(byte* xEvent, uint window)
    {
        const int WindowField = 4, AtomField = 8, StateField = 16, NewValue = 0;
        return (xEvent[0] & 0x7F) == PropertyNotify && Xcb.U32(xEvent, WindowField) == window
            && Xcb.U32(xEvent, AtomField) == X11Atoms.Selection && xEvent[StateField] == NewValue;
    }
}
