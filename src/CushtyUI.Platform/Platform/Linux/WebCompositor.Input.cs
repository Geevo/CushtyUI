using System.Text;
using CushtyUI.Platform.Wayland;
using static CushtyUI.Platform.Linux.WaylandServer;

namespace CushtyUI.Platform.Linux;

/// <summary>
/// What the app hands a page, as the compositor's seat sends it: where the pointer is (X, Y, in the page, logical px)
/// and the wheel's turn; a button's or a key's code and whether it went down; the text typed, composed (its caret at
/// Cursor) or dropped; with a key, the keyboard's modifiers and layout as the desktop's keymap numbers them.
/// </summary>
internal readonly record struct PageInput(
    PageInputKind Kind, float X = 0, float Y = 0, float DeltaX = 0, float DeltaY = 0, uint Code = 0,
    bool Down = false, string? Text = null, int Cursor = 0, KeyboardState Keyboard = default);

/// <summary>The keyboard's modifiers held, latched and locked, and its layout, as the keymap numbers them.</summary>
internal readonly record struct KeyboardState(uint Depressed, uint Latched, uint Locked, uint Group);

internal enum PageInputKind : byte
{
    Move,
    Button,
    Wheel,
    Leave,
    Focus,
    Key,
    Keymap,
    Compose,
    Commit,
    DropOver,
    DropFile,
    DropText,
    Dropped,
}

// The compositor's seat: the pointer, keyboard, input method and drops the app hands its pages, sent to the engine's
// windows as a desktop's compositor would send them its own. Keys go as the keyboard's codes with the desktop's own
// keymap, so the toolkit reads them as it would there; what an input method composes or commits goes by text input.
internal sealed unsafe partial class WebCompositor
{
    private readonly List<nint> _pointers = [];
    private readonly List<nint> _keyboards = [];
    private readonly List<nint> _dataDevices = [];
    private readonly Dictionary<nint, TextInput> _textInputs = [];
    private Surface? _pointerOn, _keyboardOn;
    private byte[]? _keymap; // the desktop's keymap, as text
    private KeyboardState _modifiers;
    private nint _offer; // the drop under way's offer
    private Surface? _dropOn;
    private readonly StringBuilder _dropped = new(); // its files as a URI list, or its text
    private bool _droppedText;

    // A text input's state as the toolkit last committed it.
    private sealed class TextInput(nint resource)
    {
        public readonly nint Resource = resource;
        public bool Enabled, PendingEnabled;
        public (int X, int Y, int Width, int Height) Caret, PendingCaret;
        public uint Commits;
        public WebSurface? Page;
    }

    /// <summary>Hands <paramref name="input"/> to <paramref name="page"/>'s window.</summary>
    public void Input(WebSurface page, in PageInput input) => Post(new Posted(Work.Input, page, null, input));

    private void Deliver(WebSurface page, in PageInput input)
    {
        if (input.Kind == PageInputKind.Keymap)
        {
            _keymap = Encoding.UTF8.GetBytes(input.Text + "\0");
            foreach (nint keyboard in _keyboards)
            {
                SendKeymap(keyboard);
            }

            return;
        }

        if (page.Surface is not { Toplevel: not 0 } surface)
        {
            return;
        }

        switch (input.Kind)
        {
            case PageInputKind.Move or PageInputKind.Button or PageInputKind.Wheel:
                Point(surface, in input);
                break;
            case PageInputKind.Leave:
                PointerLeave();
                DropLeave();
                break;
            case PageInputKind.Focus when input.Down:
                KeyboardTo(GrabOf(surface) ?? surface);
                break;
            case PageInputKind.Focus:
                DismissPopups(); // the app's keyboard went elsewhere, as a desktop's focus does: they close
                KeyboardTo(null);
                break;
            case PageInputKind.Key:
                Key(surface, in input);
                break;
            case PageInputKind.Compose or PageInputKind.Commit:
                Compose(in input);
                break;
            default:
                Drop(surface, in input);
                break;
        }
    }

    // ---- The pointer -----------------------------------------------------------

    private void Point(Surface page, in PageInput input)
    {
        Surface surface = At(page, input.X, input.Y, out float inX, out float inY);
        int x = Fixed(inX + surface.Geometry.X);
        int y = Fixed(inY + surface.Geometry.Y);
        uint time = (uint)Environment.TickCount;
        if (_pointerOn != surface)
        {
            PointerLeave();
            _pointerOn = surface;
            uint serial = wl_display_next_serial(_display);
            foreach (nint pointer in Of(_pointers, surface))
            {
                Post(pointer, 0, [WlArgument.Of(serial), WlArgument.Of(surface.Resource), WlArgument.Of(x),
                    WlArgument.Of(y)]);
            }
        }

        foreach (nint pointer in Of(_pointers, surface))
        {
            Post(pointer, 2, [WlArgument.Of(time), WlArgument.Of(x), WlArgument.Of(y)]); // motion
            if (input.Kind == PageInputKind.Wheel)
            {
                Frame(pointer); // a frame of its own: GTK 3 drops a frame's turn of the wheel when it moved too
            }

            if (input.Kind == PageInputKind.Button)
            {
                uint serial = wl_display_next_serial(_display);
                Post(pointer, 3, [WlArgument.Of(serial), WlArgument.Of(time), WlArgument.Of(input.Code),
                    WlArgument.Of(input.Down ? 1u : 0u)]);
            }
            else if (input.Kind == PageInputKind.Wheel)
            {
                const uint Continuous = 2, Vertical = 0, Horizontal = 1;
                float step = WebKitGtk.GtkVersion == 4 ? PixelsPerUnitGtk4 : PixelsPerUnitGtk3;
                if (wl_resource_get_version(pointer) >= 5)
                {
                    Post(pointer, 6, [WlArgument.Of(Continuous)]); // axis_source
                }

                if (input.DeltaY != 0)
                {
                    int turn = Fixed(input.DeltaY / step);
                    Post(pointer, 4, [WlArgument.Of(time), WlArgument.Of(Vertical), WlArgument.Of(turn)]);
                }

                if (input.DeltaX != 0)
                {
                    int turn = Fixed(input.DeltaX / step);
                    Post(pointer, 4, [WlArgument.Of(time), WlArgument.Of(Horizontal), WlArgument.Of(turn)]);
                }
            }

            Frame(pointer);
        }
    }

    private void PointerLeave()
    {
        if (_pointerOn is not { } surface)
        {
            return;
        }

        _pointerOn = null;
        uint serial = wl_display_next_serial(_display);
        foreach (nint pointer in Of(_pointers, surface))
        {
            Post(pointer, 1, [WlArgument.Of(serial), WlArgument.Of(surface.Resource)]);
            Frame(pointer);
        }
    }

    // The objects of a kind that are the client's whose surface it is: the engine's web processes connect too.
    private readonly List<nint> _ofClient = [];

    private List<nint> Of(List<nint> objects, Surface surface)
    {
        _ofClient.Clear();
        foreach (nint item in objects)
        {
            if (SameClient(item, surface.Resource))
            {
                _ofClient.Add(item);
            }
        }

        return _ofClient;
    }

    private static void Frame(nint pointer)
    {
        if (wl_resource_get_version(pointer) >= 5)
        {
            Post(pointer, 5);
        }
    }

    private static int Fixed(float value) => (int)MathF.Round(value * 256);

    // The px a unit of the wheel's value scrolls the page. GTK 3 takes a tenth of it as steps, which the engine scrolls
    // 40 px each (measured: 120 sent scrolled 480); GTK 4 scrolls 2.5 px a unit (measured: 30 sent scrolled 75). A
    // continuous source with no axis_stop, as one stop would start GTK 4's kinetic scrolling.
    private const float PixelsPerUnitGtk3 = 4;
    private const float PixelsPerUnitGtk4 = 2.5f;

    private void OnPointer(nint resource, uint opcode, WlArgument* args)
    {
        if (opcode == 0) // set_cursor(serial, surface, x, y): the page's pointer changed
        {
            (_pointerOn?.InPage().Root.Page ?? _keyboardOn?.InPage().Root.Page)?.CursorChanged();
        }
        else if (opcode == 1)
        {
            wl_resource_destroy(resource);
        }
    }

    // The surface at a point of a page, logical px, and the point in it: the popup on top there, or the page's window.
    // A press on the page with a popup open goes to the page as a grab gives it to the client that holds it, which
    // closes its own popups (a press on the rest of the app takes the keyboard and closes them: Deliver's Focus).
    private Surface At(Surface page, float x, float y, out float inX, out float inY)
    {
        Surface? top = null;
        int topX = 0, topY = 0;
        foreach (Surface surface in _surfaces.Values)
        {
            if (surface.Over == null || surface.Role != SurfaceRole.Popup)
            {
                continue;
            }

            (Surface root, int left, int over) = surface.InPage();
            (_, _, int width, int height) = surface.Geometry;
            bool inside = root == page && x >= left && y >= over && x < left + width && y < over + height;
            if (inside && (top == null || Depth(surface) > Depth(top)))
            {
                (top, topX, topY) = (surface, left, over);
            }
        }

        (inX, inY) = top == null ? (x, y) : (x - topX, y - topY);
        return top ?? page;
    }

    // How many popups deep a popup is: a menu's submenu is over the menu.
    private static int Depth(Surface surface)
    {
        int depth = 0;
        for (Surface? at = surface; at is { Role: SurfaceRole.Popup }; at = at.Parent)
        {
            depth++;
        }

        return depth;
    }

    // The deepest popup of a page that took the keyboard, or null.
    private Surface? GrabOf(Surface page)
    {
        Surface? grab = null;
        foreach (Surface surface in _surfaces.Values)
        {
            if (surface is { Grabbed: true, Popup: not 0 } && surface.InPage().Root == page
                && (grab == null || Depth(surface) > Depth(grab)))
            {
                grab = surface;
            }
        }

        return grab;
    }

    // A popup closed: off its page, and the pointer and keyboard back to what it was over.
    private void Closed(Surface popup)
    {
        popup.Hide();
        popup.Grabbed = false;
        if (_pointerOn == popup)
        {
            PointerLeave();
        }

        if (_keyboardOn == popup)
        {
            Surface page = popup.InPage().Root;
            KeyboardTo(GrabOf(page) ?? page);
        }
    }

    private void DismissPopups()
    {
        foreach (Surface surface in _surfaces.Values)
        {
            if (surface.Popup != 0)
            {
                Post(surface.Popup, 1); // popup_done
            }
        }
    }

    // ---- The keyboard ----------------------------------------------------------

    private void SendKeymap(nint keyboard)
    {
        if (_keymap is not { } keymap)
        {
            return;
        }

        const uint CloseOnExec = 1, TextV1 = 1;
        int fd = Libc.memfd_create("CushtyUI keymap", CloseOnExec);
        if (fd < 0)
        {
            return;
        }

        fixed (byte* text = keymap)
        {
            Libc.write(fd, text, (nuint)keymap.Length);
        }

        Post(keyboard, 0, [WlArgument.Of(TextV1), WlArgument.Of(fd), WlArgument.Of((uint)keymap.Length)]);
        Libc.close(fd); // libwayland sent its own copy
        if (wl_resource_get_version(keyboard) >= 4)
        {
            Post(keyboard, 5, [WlArgument.Of(0), WlArgument.Of(0)]); // repeat_info: none, the app's keys repeat
        }
    }

    private void KeyboardTo(Surface? surface)
    {
        if (_keyboardOn == surface)
        {
            return;
        }

        uint serial = wl_display_next_serial(_display);
        if (_keyboardOn is { } left)
        {
            foreach (nint keyboard in Of(_keyboards, left))
            {
                Post(keyboard, 2, [WlArgument.Of(serial), WlArgument.Of(left.Resource)]);
            }

            foreach (TextInput input in _textInputs.Values)
            {
                if (SameClient(input.Resource, left.Resource))
                {
                    Post(input.Resource, 1, [WlArgument.Of(left.Resource)]);
                }
            }
        }

        _keyboardOn = surface;
        if (surface == null)
        {
            return;
        }

        OfferClipboard(surface);
        var none = new WlArray();
        foreach (nint keyboard in Of(_keyboards, surface))
        {
            Post(keyboard, 1, [WlArgument.Of(serial), WlArgument.Of(surface.Resource), WlArgument.Of((nint)(&none))]);
            SendModifiers(keyboard, serial);
        }

        foreach (TextInput input in _textInputs.Values)
        {
            if (SameClient(input.Resource, surface.Resource))
            {
                input.Page = surface.Page;
                Post(input.Resource, 0, [WlArgument.Of(surface.Resource)]);
            }
        }
    }

    private void SendModifiers(nint keyboard, uint serial) =>
        Post(keyboard, 4,
            [
                WlArgument.Of(serial), WlArgument.Of(_modifiers.Depressed), WlArgument.Of(_modifiers.Latched),
                WlArgument.Of(_modifiers.Locked), WlArgument.Of(_modifiers.Group),
            ]);

    private void Key(Surface page, in PageInput input)
    {
        Surface surface = GrabOf(page) ?? page; // an open menu reads the keys
        KeyboardTo(surface);
        uint serial = wl_display_next_serial(_display);
        bool changed = input.Keyboard != _modifiers;
        _modifiers = input.Keyboard;
        foreach (nint keyboard in Of(_keyboards, surface))
        {
            if (changed)
            {
                SendModifiers(keyboard, serial);
            }

            Post(keyboard, 3, [WlArgument.Of(serial), WlArgument.Of((uint)Environment.TickCount),
                WlArgument.Of(input.Code), WlArgument.Of(input.Down ? 1u : 0u)]);
        }
    }

    // ---- The input method ------------------------------------------------------

    private void OnTextInputManager(nint resource, uint opcode, WlArgument* args)
    {
        if (opcode == 0)
        {
            wl_resource_destroy(resource);
            return;
        }

        nint made = MakeLike(resource, Interfaces.TextInput, args[0].Unsigned, Kind.TextInput);
        var input = new TextInput(made);
        _textInputs[made] = input;
        if (_keyboardOn is { } focused && SameClient(made, focused.Resource))
        {
            input.Page = focused.Page;
            Post(made, 0, [WlArgument.Of(focused.Resource)]);
        }
    }

    private void OnTextInput(nint resource, uint opcode, WlArgument* args)
    {
        TextInput input = _textInputs[resource];
        switch (opcode)
        {
            case 0:
                wl_resource_destroy(resource);
                break;
            case 1:
                input.PendingEnabled = true;
                break;
            case 2:
                input.PendingEnabled = false;
                break;
            case 6:
                input.PendingCaret = (args[0].Int, args[1].Int, args[2].Int, args[3].Int);
                break;
            case 7: // commit: the state asked for since the last
                input.Commits++;
                input.Enabled = input.PendingEnabled;
                input.Caret = input.PendingCaret;
                input.Page?.TextChanged(input.Enabled, input.Caret);
                break;
        }
    }

    // The composition so far (Compose; Cursor its caret, in UTF-16 units, -1 at its end) or the text committed.
    private void Compose(in PageInput input)
    {
        foreach (TextInput text in _textInputs.Values)
        {
            if (!text.Enabled || _keyboardOn is not { } focused || !SameClient(text.Resource, focused.Resource))
            {
                continue;
            }

            string value = input.Text ?? "";
            fixed (byte* utf8 = Wl.Utf8(value))
            {
                if (input.Kind == PageInputKind.Compose)
                {
                    int caret = input.Cursor < 0 || input.Cursor > value.Length
                        ? Encoding.UTF8.GetByteCount(value)
                        : Encoding.UTF8.GetByteCount(value.AsSpan(0, input.Cursor));
                    Post(text.Resource, 2, [WlArgument.Of((nint)utf8), WlArgument.Of(caret), WlArgument.Of(caret)]);
                }
                else
                {
                    Post(text.Resource, 3, [WlArgument.Of((nint)utf8)]);
                }
            }

            Post(text.Resource, 5, [WlArgument.Of(text.Commits)]); // done
        }
    }

    // ---- Drops from other apps -------------------------------------------------

    private void Drop(Surface surface, in PageInput input)
    {
        switch (input.Kind)
        {
            case PageInputKind.DropOver:
                DropOver(surface, input.X, input.Y);
                break;
            case PageInputKind.DropFile:
                _dropped.Append(FileAddress(input.Text ?? "")).Append("\r\n");
                break;
            case PageInputKind.DropText:
                _droppedText = true;
                _dropped.Append(input.Text);
                break;
            case PageInputKind.Dropped when _dropOn != null:
                foreach (nint device in Of(_dataDevices, _dropOn))
                {
                    Post(device, 4); // drop: the toolkit asks for the data next
                }

                break;
        }
    }

    private void DropOver(Surface surface, float atX, float atY)
    {
        int x = Fixed(atX + surface.Geometry.X);
        int y = Fixed(atY + surface.Geometry.Y);
        if (_dropOn == surface)
        {
            foreach (nint device in Of(_dataDevices, surface))
            {
                Post(device, 3, [WlArgument.Of((uint)Environment.TickCount), WlArgument.Of(x), WlArgument.Of(y)]);
            }

            return;
        }

        DropLeave();
        _dropOn = surface;
        _dropped.Clear();
        _droppedText = false;
        uint serial = wl_display_next_serial(_display);
        foreach (nint device in Of(_dataDevices, surface))
        {
            nint offer = wl_resource_create(wl_resource_get_client(device), Interfaces.DataOffer,
                wl_resource_get_version(device), 0);
            wl_resource_set_dispatcher(offer, &Dispatch, (nint)Kind.DataOffer, 0, &Destroyed);
            _offer = offer;
            Post(device, 0, [WlArgument.Of(offer)]); // data_offer
            PostText(offer, 0, "text/uri-list");
            PostText(offer, 0, "text/plain;charset=utf-8");
            if (wl_resource_get_version(offer) >= 3)
            {
                Post(offer, 1, [WlArgument.Of(1u)]); // source_actions: copy
            }

            Post(device, 1, [WlArgument.Of(serial), WlArgument.Of(surface.Resource), WlArgument.Of(x),
                WlArgument.Of(y), WlArgument.Of(offer)]);
            if (wl_resource_get_version(offer) >= 3)
            {
                Post(offer, 2, [WlArgument.Of(1u)]); // action: copy
            }
        }
    }

    private void DropLeave()
    {
        if (_dropOn == null)
        {
            return;
        }

        Surface left = _dropOn;
        _dropOn = null;
        foreach (nint device in Of(_dataDevices, left))
        {
            Post(device, 2); // leave
        }
    }

    private void OnDataOffer(nint resource, uint opcode, WlArgument* args)
    {
        switch (opcode)
        {
            case 1 when _clipboardOffers.TryGetValue(resource, out Surface? pasting):
                ClipboardAsked(pasting, args[1].Int);
                break;
            case 1: // receive(mime, fd): the dropped files' addresses, or its text
                string mime = Wl.Text((byte*)args[0].Pointer) ?? "";
                int fd = args[1].Int;
                bool files = mime == "text/uri-list";
                if (files != _droppedText)
                {
                    byte[] data = Encoding.UTF8.GetBytes(_dropped.ToString());
                    fixed (byte* bytes = data)
                    {
                        Libc.write(fd, bytes, (nuint)data.Length);
                    }
                }

                Libc.close(fd);
                break;
            case 2:
                wl_resource_destroy(resource);
                break;
            case 3: // finish: the drop is done
                _dropOn = null;
                break;
        }
    }

    // A file's path as a file: address, each byte outside the unreserved set and '/' escaped.
    private static string FileAddress(string path)
    {
        var address = new StringBuilder("file://");
        foreach (byte value in Encoding.UTF8.GetBytes(path))
        {
            bool plain = value is (>= (byte)'a' and <= (byte)'z') or (>= (byte)'A' and <= (byte)'Z')
                or (>= (byte)'0' and <= (byte)'9') or (byte)'/' or (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~';
            if (plain)
            {
                address.Append((char)value);
            }
            else
            {
                address.Append('%').Append(value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return address.ToString();
    }
}
