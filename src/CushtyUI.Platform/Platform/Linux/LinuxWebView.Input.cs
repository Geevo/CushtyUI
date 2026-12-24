using System.Numerics;
using System.Runtime.InteropServices;
using CushtyUI.Rendering;

namespace CushtyUI.Platform.Linux;

// The page's input, which the window hands it as it's drawn in the window's own pixels: the pointer and the wheel,
// keys by where they are on the keyboard (the engine reads them with the desktop's keymap), what an input method
// composes, files and text dropped from other apps; and back from the page, its pointer and whether it takes text.
internal sealed unsafe partial class LinuxWebView
{
    private readonly HashSet<uint> _pressed = []; // keys the page was told went down and not yet up
    private int _keymapVersion = -1;
    private bool _typedByKey; // the last key typed its own text in the page: the window's copy of it isn't sent
    private PointerCursor _cursor; // the toolkit's thread
    private int _takesText;
    private RectF _caret;

    public bool TakesText(out RectF caret)
    {
        caret = _caret;
        return Volatile.Read(ref _takesText) != 0;
    }

    public void Pointer(in PlatformEvent input, float x, float y)
    {
        _typedByKey = false;
        if (input.Kind == PlatformEventKind.PointerDown && input.Button == PointerButton.Right)
        {
            _menuAt = new Vector2(_placedAt.X + x, _placedAt.Y + y); // where the app's menu opens
        }

        PageInput sent = input.Kind switch
        {
            PlatformEventKind.PointerMove => new PageInput(PageInputKind.Move, x, y),
            PlatformEventKind.PointerDown or PlatformEventKind.PointerUp => new PageInput(PageInputKind.Button, x, y,
                Code: ButtonCode(input.Button), Down: input.Kind == PlatformEventKind.PointerDown),
            PlatformEventKind.Wheel => new PageInput(PageInputKind.Wheel, x, y, input.DeltaX, input.DeltaY),
            PlatformEventKind.DropPosition => new PageInput(PageInputKind.DropOver, x, y),
            PlatformEventKind.DropFile => new PageInput(PageInputKind.DropFile, Text: Piece(in input)),
            PlatformEventKind.DropText => new PageInput(PageInputKind.DropText, Text: Piece(in input)),
            PlatformEventKind.DropComplete => new PageInput(PageInputKind.Dropped),
            _ => new PageInput(PageInputKind.Leave),
        };
        _compositor.Input(_surface, in sent);
    }

    // A dropped file's path or text, whole: the window sends a long one in pieces, each but the last Continued.
    private string? _piece;

    private string? Piece(in PlatformEvent input)
    {
        string text = (_piece ?? "") + PlatformEvent.GetText(in input).ToString();
        _piece = input.Continued ? text : null;
        return input.Continued ? null : text;
    }

    // Linux's codes for the buttons: BTN_LEFT, BTN_MIDDLE, BTN_RIGHT, BTN_SIDE, BTN_EXTRA.
    private static uint ButtonCode(PointerButton button) => button switch
    {
        PointerButton.Middle => 0x112,
        PointerButton.Right => 0x111,
        PointerButton.Back => 0x113,
        PointerButton.Forward => 0x114,
        _ => 0x110,
    };

    public void Key(in PlatformEvent input)
    {
        uint code = input.ScanCode != 0 ? input.ScanCode : CodeOf(input.Key);
        bool down = input.Kind == PlatformEventKind.KeyDown;
        if (code == 0 || (!down && !_pressed.Remove(code)))
        {
            return; // not a key the page knows, or one it wasn't told went down
        }

        if (down)
        {
            _pressed.Add(code);
        }

        const KeyModifiers Shortcut = KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta;
        _typedByKey = down && (input.Modifiers & Shortcut) == 0;
        SendKeymap();
        KeyboardState keyboard = input.ScanCode != 0
            ? new KeyboardState(Xkb.Depressed, Xkb.Latched, Xkb.Locked, Xkb.Group)
            : new KeyboardState(Held(input.Modifiers), 0, 0, 0); // a key a script pressed: its own modifiers
        _compositor.Input(_surface, new PageInput(PageInputKind.Key, Code: code, Down: down, Keyboard: keyboard));
    }

    // The key's place on the keyboard where the window didn't say (a key a script pressed): the key with that code,
    // or the one that types that character with the desktop's layout.
    private static uint CodeOf(int key)
    {
        const uint Last = 255;
        for (uint evdev = 1; evdev <= Last; evdev++)
        {
            if (LinuxKeys.Fixed(evdev) == key)
            {
                return evdev;
            }
        }

        if (Xkb.Keymap == 0)
        {
            return 0;
        }

        for (uint evdev = 1; evdev <= Last; evdev++)
        {
            uint* syms;
            int count = Xkb.xkb_keymap_key_get_syms_by_level(Xkb.Keymap, evdev + 8, 0, 0, &syms);
            if (count > 0 && LinuxKeys.FromCharacter(Xkb.xkb_keysym_to_utf32(syms[0])) == key)
            {
                return evdev;
            }
        }

        return 0;
    }

    // The keymap's bits for the modifiers held.
    private static uint Held(KeyModifiers modifiers)
    {
        uint held = 0;
        held |= Bit(modifiers, KeyModifiers.Shift, "Shift\0"u8);
        held |= Bit(modifiers, KeyModifiers.Ctrl, "Control\0"u8);
        held |= Bit(modifiers, KeyModifiers.Alt, "Mod1\0"u8);
        held |= Bit(modifiers, KeyModifiers.Meta, "Mod4\0"u8);
        return held;
    }

    private static uint Bit(KeyModifiers modifiers, KeyModifiers modifier, ReadOnlySpan<byte> name)
    {
        if ((modifiers & modifier) == 0 || Xkb.Keymap == 0)
        {
            return 0;
        }

        fixed (byte* text = name)
        {
            uint index = Xkb.xkb_keymap_mod_get_index(Xkb.Keymap, text);
            return index < 32 ? 1u << (int)index : 0;
        }
    }

    // The desktop's keymap, the first time and when it changes (another layout).
    private void SendKeymap()
    {
        int version = Volatile.Read(ref Xkb.KeymapVersion);
        if (version == _keymapVersion || Xkb.Keymap == 0)
        {
            return;
        }

        _keymapVersion = version;
        const int TextV1 = 1;
        byte* text = Xkb.xkb_keymap_get_as_string(Xkb.Keymap, TextV1);
        if (text == null)
        {
            return;
        }

        string keymap = Marshal.PtrToStringUTF8((nint)text) ?? "";
        Libc.free(text);
        _compositor.Input(_surface, new PageInput(PageInputKind.Keymap, Text: keymap));
    }

    // Keys the page was told went down go up as it loses the keyboard, so none sticks.
    private void ReleaseKeys()
    {
        foreach (uint code in _pressed)
        {
            var keyboard = new KeyboardState(Xkb.Depressed, Xkb.Latched, Xkb.Locked, Xkb.Group);
            _compositor.Input(_surface, new PageInput(PageInputKind.Key, Code: code, Down: false, Keyboard: keyboard));
        }

        _pressed.Clear();
    }

    public void Text(in PlatformEvent input)
    {
        if (input.Kind == PlatformEventKind.TextInput && _typedByKey)
        {
            _typedByKey = false; // the key just sent types it in the page itself
            return;
        }

        _typedByKey = false;
        PageInputKind kind = input.Kind == PlatformEventKind.TextEditing ? PageInputKind.Compose : PageInputKind.Commit;
        string text = PlatformEvent.GetText(in input).ToString();
        _compositor.Input(_surface, new PageInput(kind, Text: text, Cursor: input.EditCursor));
    }

    // ---- Back from the page ---------------------------------------------------

    // The compositor's thread: the toolkit set a pointer; which one is read on its own thread, and the element shows
    // it.
    private void AskedForCursor() => OnView(view =>
    {
        PointerCursor cursor = WebKitGtk.CursorOf(view);
        if (cursor != _cursor)
        {
            _cursor = cursor;
            OnApp(page => page._events.CursorChanged(cursor));
        }
    });

    // The compositor's thread: a field took or gave up text, or its caret moved (in the window's px, which are
    // the view's).
    private void AskedForText(bool takes, (int X, int Y, int Width, int Height) caret)
    {
        _caret = new RectF(caret.X, caret.Y, caret.Width, caret.Height);
        Volatile.Write(ref _takesText, takes ? 1 : 0);
        Tell(NativeViewNews.None); // the window looks at its fields again: no message, no render
    }

    private void Tell(NativeViewNews news)
    {
        Interlocked.Or(ref _news, (int)news);
        if (Interlocked.Exchange(ref _posted, 1) == 0 && _app != null)
        {
            _app.Post(static state => ((LinuxWebView)state!).TellSite(), this);
        }
    }
}
