using System.Text;
using CushtyUI.Platform.Wayland;
using static CushtyUI.Platform.Linux.WaylandServer;

namespace CushtyUI.Platform.Linux;

// The clipboard between the pages and the window's: what a page copies (its data device's selection) is read and put
// on the window's clipboard, Wayland's or X11's, and the page is told the clipboard is the window's again; what a page
// pastes is read from the window's clipboard as it asks. So the clipboard a page sees is always the system's.
internal sealed unsafe partial class WebCompositor
{
    private const string PlainText = "text/plain;charset=utf-8";
    private const string Html = "text/html";
    private const int MostCopied = 16 << 20; // bytes read from a page's copy at most
    private const int ReadWait = 5000; // ms a page has to write what it copied

    // The text types a page is offered the clipboard as: what each toolkit asks for.
    private static readonly string[] OfferedTypes = [PlainText, "text/plain", "UTF8_STRING", "TEXT", "STRING"];

    private readonly Dictionary<nint, List<string>> _sources = []; // a page's data source → the types it offers
    private readonly Dictionary<nint, Surface> _clipboardOffers = []; // an offer of the window's clipboard → whose
    private nint _taking; // the source being read: a toolkit may set the same one twice

    private void OnDataSource(nint resource, uint opcode, WlArgument* args)
    {
        switch (opcode)
        {
            case 0: // offer(mime)
                if (!_sources.TryGetValue(resource, out List<string>? types))
                {
                    types = [];
                    _sources[resource] = types;
                }

                types.Add(Wl.Text((byte*)args[0].Pointer) ?? "");
                break;
            case 1:
                wl_resource_destroy(resource);
                break;
        }
    }

    private void OnDataDevice(nint resource, uint opcode, WlArgument* args)
    {
        switch (opcode)
        {
            case 1: // set_selection(source, serial): the page copied
                nint source = args[0].Pointer;
                bool copied = source != 0 && source != _taking;
                if (copied && FocusedOf(resource) is { } surface && PageOf(surface) is { } page)
                {
                    TakeSelection(source, page, surface);
                }

                break;
            case 2:
                wl_resource_destroy(resource);
                break;
        }
    }

    // The client's surface with the keyboard, or null: only a page the person is in copies.
    private Surface? FocusedOf(nint resource) =>
        _keyboardOn is { } focused && SameClient(resource, focused.Resource) ? focused : null;

    // The page a surface is, or that a popup is shown over.
    private static WebSurface? PageOf(Surface surface) => surface.Page ?? surface.Over;

    // Reads what the page copied off the compositor's thread, gives it to the window's clipboard, then takes the
    // selection back from the page, so what it pastes next comes from the window's clipboard too.
    private void TakeSelection(nint source, WebSurface page, Surface surface)
    {
        List<string> types = _sources.TryGetValue(source, out List<string>? offered) ? offered : [];
        string? textType = TextTypeOf(types);
        if (textType == null)
        {
            return; // an image or a file: the window's clipboard takes text
        }

        _taking = source;
        int textFd = AskFor(source, textType);
        int htmlFd = types.Contains(Html) ? AskFor(source, Html) : -1;
        new Thread(() =>
        {
            string? text = ReadAll(textFd);
            string? html = htmlFd >= 0 ? ReadAll(htmlFd) : null;
            if (text != null)
            {
                page.ClipboardSet?.Invoke(text, html);
            }

            Post(new Posted(Work.Run, null, null, Run: () =>
            {
                _taking = 0;
                if (_sources.ContainsKey(source))
                {
                    Post(source, 2); // cancelled: the page no longer holds the clipboard
                }

                if (_keyboardOn == surface)
                {
                    OfferClipboard(surface);
                }
            }));
        })
        { IsBackground = true, Name = "CushtyUI page copy" }.Start();
    }

    // The text type to read of those a page offers, the UTF-8 one first; null for none.
    internal static string? TextTypeOf(IReadOnlyList<string> types)
    {
        foreach (string wanted in OfferedTypes)
        {
            foreach (string type in types)
            {
                if (type.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return type;
                }
            }
        }

        return null;
    }

    // Asks the page's source to write one type into a pipe: the end to read it from.
    private static int AskFor(nint source, string type)
    {
        const int CloseOnExec = 0x80000; // O_CLOEXEC
        int* fds = stackalloc int[2];
        if (Libc.pipe2(fds, CloseOnExec) != 0)
        {
            return -1;
        }

        fixed (byte* mime = Wl.Utf8(type))
        {
            Post(source, 1, [WlArgument.Of((nint)mime), WlArgument.Of(fds[1])]); // send: the client has its copy
        }

        Libc.close(fds[1]);
        return fds[0];
    }

    // All a pipe holds till its writer closes it, as UTF-8, waiting a while for each part; null if none came.
    private static string? ReadAll(int fd)
    {
        if (fd < 0)
        {
            return null;
        }

        var read = new MemoryStream();
        byte* buffer = stackalloc byte[16384];
        var poll = new PollFd { Fd = fd, Events = Libc.PollIn };
        while (read.Length < MostCopied && Libc.poll(&poll, 1, ReadWait) > 0)
        {
            nint count = Libc.read(fd, buffer, 16384);
            if (count <= 0)
            {
                break;
            }

            read.Write(new ReadOnlySpan<byte>(buffer, (int)count));
        }

        Libc.close(fd);
        return read.Length > 0 ? Encoding.UTF8.GetString(read.GetBuffer(), 0, (int)read.Length) : null;
    }

    // Tells the page's client the clipboard is the window's, as text: read when the page pastes. Sent as its surface
    // takes the keyboard, before the keyboard's enter, as a desktop's compositor does.
    private void OfferClipboard(Surface surface)
    {
        foreach (nint device in Of(_dataDevices, surface))
        {
            nint offer = wl_resource_create(wl_resource_get_client(device), Interfaces.DataOffer,
                wl_resource_get_version(device), 0);
            wl_resource_set_dispatcher(offer, &Dispatch, (nint)Kind.DataOffer, 0, &Destroyed);
            _clipboardOffers[offer] = surface;
            Post(device, 0, [WlArgument.Of(offer)]); // data_offer
            foreach (string type in OfferedTypes)
            {
                PostText(offer, 0, type);
            }

            Post(device, 5, [WlArgument.Of(offer)]); // selection
        }
    }

    // The page pastes: the window's clipboard read on the app's thread, written to the page off the compositor's.
    private void ClipboardAsked(Surface surface, int fd)
    {
        if (PageOf(surface) is not { ClipboardAsked: { } ask })
        {
            Libc.close(fd);
            return;
        }

        ask(text =>
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text ?? "");
            new Thread(() =>
            {
                fixed (byte* data = bytes)
                {
                    nint written = 0;
                    while (written < bytes.Length)
                    {
                        nint count = Libc.write(fd, data + written, (nuint)(bytes.Length - written));
                        if (count <= 0)
                        {
                            break; // the page stopped reading
                        }

                        written += count;
                    }
                }

                Libc.close(fd);
            })
            { IsBackground = true, Name = "CushtyUI page paste" }.Start();
        });
    }
}
