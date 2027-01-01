using System.Diagnostics;
using System.Text;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.Wayland;

/// <summary>
/// The clipboard and drops, both through <c>wl_data_device</c>: what another app offers is read through a pipe; what
/// this app copies is kept here and written to whoever asks.
/// </summary>
internal static unsafe partial class WaylandConnection
{
    public static nint DataDevice;
    private const string PlainText = "text/plain;charset=utf-8", Html = "text/html", PngType = "image/png";

    private static readonly Dictionary<nint, List<string>> Offers = [];
    private static nint s_selection; // the offer on the clipboard, another app's; 0 when it's ours or empty
    private static nint s_source; // our offer on the clipboard
    private static string s_copiedText = "", s_copiedHtml = "";
    private static byte[]? s_copiedPng; // a picture, in place of text

    private static nint s_dropOffer;
    private static WaylandWindow? s_dropWindow;
    private static float s_dropX, s_dropY;

    private static void OnDataDevice(uint opcode, WlArgument* args)
    {
        switch (opcode)
        {
            case 0: // data_offer(new offer): its types come next
                Offers[args[0].Pointer] = [];
                Listen(args[0].Pointer, WaylandObject.DataOffer);
                break;
            case 1: // enter(serial, surface, x, y, offer)
                DropEnter(args[0].Unsigned, BySurface(args[1].Pointer), args[2].Fixed, args[3].Fixed, args[4].Pointer);
                break;
            case 2: // leave
                DropLeave();
                break;
            case 3: // motion(time, x, y)
                if (s_dropWindow is { } window)
                {
                    (s_dropX, s_dropY) = window.ToWindow(args[1].Fixed, args[2].Fixed);
                    DropEvent(PlatformEventKind.DropPosition, window);
                }

                break;
            case 4: // drop
                Drop();
                break;
            case 5: // selection(offer or null)
                if (s_selection != 0 && s_selection != s_dropOffer)
                {
                    Forget(s_selection);
                }

                s_selection = args[0].Pointer;
                break;
            default:
                break;
        }
    }

    private static void OnDataOffer(nint offer, uint opcode, WlArgument* args)
    {
        if (opcode == 0 && Offers.TryGetValue(offer, out List<string>? types))
        {
            types.Add(Wl.Text((byte*)args[0].Pointer) ?? "");
        }
    }

    private static void Forget(nint offer)
    {
        Offers.Remove(offer);
        Wl.Destroy(offer, 2);
    }

    private static string? Pick(nint offer, params string[] wanted)
    {
        if (!Offers.TryGetValue(offer, out List<string>? types))
        {
            return null;
        }

        foreach (string type in wanted)
        {
            if (types.Contains(type))
            {
                return type;
            }
        }

        return null;
    }

    // Reads what another app offers as this type: it writes into a pipe, which is read to its end (up to a second).
    // The offer's receive request is opcode 1 on wl_data_offer, 0 on a primary selection's.
    private static byte[] Receive(nint offer, string type, uint receive = 1)
    {
        const int CloseOnExec = 0x80000;
        int* fds = stackalloc int[2];
        if (Libc.pipe2(fds, CloseOnExec) != 0)
        {
            return [];
        }

        byte[] typeBytes = Wl.Utf8(type);
        fixed (byte* typeText = typeBytes)
        {
            Wl.Request(offer, receive, [WlArgument.Of((nint)typeText), WlArgument.Of(fds[1])]);
        }

        Libc.close(fds[1]);
        Wl.wl_display_flush(Display);
        var read = new List<byte>();
        byte* buffer = stackalloc byte[4096];
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
        while (Stopwatch.GetTimestamp() < deadline)
        {
            var poll = new PollFd { Fd = fds[0], Events = Libc.PollIn };
            if (Libc.poll(&poll, 1, 100) <= 0)
            {
                continue;
            }

            nint count = Libc.read(fds[0], buffer, 4096);
            if (count <= 0)
            {
                break;
            }

            read.AddRange(new ReadOnlySpan<byte>(buffer, (int)count));
        }

        Libc.close(fds[0]);
        return [.. read];
    }

    /// <summary>
    /// Puts text, and HTML beside it unless empty, on the clipboard, or a picture as a PNG. False without a clipboard
    /// to put it on.
    /// </summary>
    public static bool SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html, byte[]? png = null)
    {
        if (DataDeviceManager == 0 || DataDevice == 0)
        {
            return false;
        }

        s_copiedText = text.ToString();
        s_copiedHtml = html.ToString();
        s_copiedPng = png;
        if (s_source != 0)
        {
            Wl.Destroy(s_source, 1);
        }

        s_source = Wl.Create(DataDeviceManager, 0, WaylandProtocols.DataSource, [default]);
        Listen(s_source, WaylandObject.DataSource);
        if (png != null)
        {
            Offer(s_source, PngType);
        }
        else
        {
            Offer(s_source, PlainText);
            Offer(s_source, "text/plain");
            Offer(s_source, "UTF8_STRING");
        }

        if (html.Length > 0)
        {
            Offer(s_source, Html);
        }

        Wl.Request(DataDevice, 1, [WlArgument.Of(s_source), WlArgument.Of(InputSerial)]);
        Wl.wl_display_flush(Display);
        return true;
    }

    private static void Offer(nint source, string type) => Wl.RequestText(source, 0, type);

    private static void OnDataSource(nint source, uint opcode, WlArgument* args)
    {
        if (source == s_dragSource)
        {
            OnDragSource(opcode, args);
            return;
        }

        switch (opcode)
        {
            case 1: // send(type, fd)
                string type = Wl.Text((byte*)args[0].Pointer) ?? "";
                if (s_copiedPng is { } png)
                {
                    WriteInBackground(args[1].Int, png);
                    break;
                }

                WriteAndClose(args[1].Int, type == Html ? s_copiedHtml : s_copiedText);
                break;
            case 2: // cancelled: another app's copy replaced ours
                Wl.Destroy(source, 1);
                if (source == s_source)
                {
                    s_source = 0;
                }

                break;
            default:
                break;
        }
    }

    // A picture, or many files' addresses, is more than a pipe holds, so it's written as fast as the other app reads
    // it, off the app's thread.
    private static void WriteInBackground(int fd, byte[] bytes) =>
        ThreadPool.UnsafeQueueUserWorkItem(
            static to => WriteAndClose(to.fd, to.bytes), (fd, bytes), preferLocal: false);

    // Writes text to the pipe another app reads what we offer from, and closes our end.
    private static void WriteAndClose(int fd, string text) => WriteAndClose(fd, Encoding.UTF8.GetBytes(text));

    private static void WriteAndClose(int fd, byte[] bytes)
    {
        const int PatienceMs = 5000;
        fixed (byte* data = bytes)
        {
            for (int written = 0; written < bytes.Length;)
            {
                // The other app made the pipe, and may have made it one whose writes don't wait for room.
                var room = new PollFd { Fd = fd, Events = Libc.PollOut };
                if (Libc.poll(&room, 1, PatienceMs) <= 0)
                {
                    break;
                }

                nint count = Libc.write(fd, data + written, (nuint)(bytes.Length - written));
                if (count <= 0)
                {
                    break;
                }

                written += (int)count;
            }
        }

        Libc.close(fd);
    }

    /// <summary>The clipboard's text or HTML into <paramref name="buffer"/>; 0 when it has none.</summary>
    public static int GetClipboard(ref char[] buffer, bool html)
    {
        string text;
        if (s_source != 0)
        {
            text = html ? s_copiedHtml : s_copiedText; // ours: the compositor would ask us, and we'd wait on ourselves
        }
        else if (s_selection != 0 && Pick(s_selection, html ? [Html] : [PlainText, "text/plain", "UTF8_STRING"])
            is { } type)
        {
            text = Encoding.UTF8.GetString(Receive(s_selection, type));
        }
        else
        {
            return 0;
        }

        return CopyOut(text, ref buffer);
    }

    /// <summary>What another app put on the clipboard in the first of these types it offers, or null.</summary>
    public static byte[]? GetClipboardData(params string[] types)
    {
        if (s_source != 0)
        {
            return types.Contains(PngType) ? s_copiedPng : null; // ours
        }

        if (s_selection == 0 || Pick(s_selection, types) is not { } type)
        {
            return null;
        }

        return Receive(s_selection, type) is { Length: > 0 } data ? data : null;
    }

    private static int CopyOut(string text, ref char[] buffer)
    {
        if (buffer.Length < text.Length)
        {
            buffer = new char[Math.Max(buffer.Length * 2, text.Length)];
        }

        text.CopyTo(buffer);
        return text.Length;
    }

    private static void DropEnter(uint serial, WaylandWindow? window, float x, float y, nint offer)
    {
        DropLeave();
        if (window == null || offer == 0)
        {
            return;
        }

        string? type = Pick(offer, UriList.Type, PlainText, "text/plain");
        byte[] typeBytes = Wl.Utf8(type ?? "");
        fixed (byte* typeText = typeBytes)
        {
            Wl.Request(offer, 0, [WlArgument.Of(serial), WlArgument.Of(type == null ? 0 : (nint)typeText)]);
        }

        if (type == null)
        {
            return;
        }

        if (Wl.wl_proxy_get_version(offer) >= 3)
        {
            Wl.Request(offer, 4, [WlArgument.Of(CopyAction), WlArgument.Of(CopyAction)]); // set_actions
        }

        (s_dropOffer, s_dropWindow) = (offer, window);
        (s_dropX, s_dropY) = window.ToWindow(x, y);
        DropEvent(PlatformEventKind.DropBegin, window);
        DropEvent(PlatformEventKind.DropPosition, window);
    }

    private static void DropEvent(PlatformEventKind kind, WaylandWindow window)
    {
        PlatformEvent drop = Event(kind, window);
        drop.X = s_dropX;
        drop.Y = s_dropY;
        Enqueue(drop);
    }

    private static void DropLeave()
    {
        if (s_dropWindow is { } window)
        {
            DropEvent(PlatformEventKind.DropComplete, window);
        }

        if (s_dropOffer != 0 && s_dropOffer != s_selection)
        {
            Forget(s_dropOffer);
        }

        (s_dropOffer, s_dropWindow) = (0, null);
    }

    private static void Drop()
    {
        if (s_dropWindow is not { } window || s_dropOffer == 0)
        {
            return;
        }

        if (Pick(s_dropOffer, UriList.Type) is { } uris)
        {
            foreach (string path in UriList.Files(ReceiveDrop(s_dropOffer, uris)))
            {
                TextEvent(PlatformEventKind.DropFile, window, path);
            }
        }
        else if (Pick(s_dropOffer, PlainText, "text/plain") is { } plain)
        {
            TextEvent(PlatformEventKind.DropText, window, Encoding.UTF8.GetString(ReceiveDrop(s_dropOffer, plain)));
        }

        if (Wl.wl_proxy_get_version(s_dropOffer) >= 3)
        {
            Wl.Request(s_dropOffer, 3); // finish
        }

        DropLeave();
    }

    // A text event, in pieces of MaxText with Continued on all but the last.
    private static void TextEvent(PlatformEventKind kind, WaylandWindow window, string text)
    {
        int start = 0;
        do
        {
            PlatformEvent piece = Event(kind, window);
            piece.X = s_dropX;
            piece.Y = s_dropY;
            start += Math.Max(1, piece.SetText(text.AsSpan(start)));
            piece.Continued = start < text.Length;
            Enqueue(piece);
        }
        while (start < text.Length);
    }
}
