using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GpuCs.Platform;

public enum PlatformEventKind : byte
{
    None,
    Quit,
    CloseRequested,
    /// <summary>
    /// Pixel size and/or DPI scale changed. <see cref="PlatformEvent.Width"/>/<see cref="PlatformEvent.Height"/> are
    /// physical pixels.
    /// </summary>
    Resized,
    PointerMove,
    PointerDown,
    PointerUp,
    PointerLeave,
    KeyDown,
    KeyUp,
    Hidden,
    Shown,
    /// <summary>
    /// Wheel or trackpad scroll at (X, Y); <see cref="PlatformEvent.DeltaX"/>/<see cref="PlatformEvent.DeltaY"/> are
    /// logical px (positive = content moves up/left).
    /// </summary>
    Wheel,
    /// <summary>
    /// Sent by the host when the render thread moved content on its own (scrolling), so what is under the
    /// pointer may have changed without the pointer moving.
    /// </summary>
    PresentationChanged,
    /// <summary>
    /// The platform needs a frame at the current size (<see cref="PlatformEvent.Width"/>/
    /// <see cref="PlatformEvent.Height"/> in physical pixels). Hosts present one even when nothing changed; interactive
    /// resizes stall without it.
    /// </summary>
    Exposed,
    /// <summary>
    /// Committed text (typing, an IME commit, a dead-key result): <see cref="PlatformEvent.GetText"/>. Only while text
    /// input is on.
    /// </summary>
    TextInput,
    /// <summary>
    /// IME composition in progress: <see cref="PlatformEvent.GetText"/> is the whole uncommitted string (empty =
    /// composition ended) and <see cref="PlatformEvent.EditCursor"/> the cursor inside it.
    /// </summary>
    TextEditing,
    /// <summary>The window got keyboard focus (it is the active window).</summary>
    Activated,
    /// <summary>The window lost keyboard focus.</summary>
    Deactivated,
    /// <summary>
    /// Nothing happened in the window: something outside the event queue (the accessibility bridge) asked the
    /// app thread to run. Hosts look at it after the batch.
    /// </summary>
    Wake,
    /// <summary>Something is being dragged into the window from another app.</summary>
    DropBegin,
    /// <summary>The drag from another app is at (X, Y).</summary>
    DropPosition,
    /// <summary>
    /// A dropped file's path (<see cref="PlatformEvent.GetText"/>). Paths longer than
    /// <see cref="PlatformEvent.MaxText"/> arrive in pieces: <see cref="PlatformEvent.Continued"/> says more of the
    /// same path follows.
    /// </summary>
    DropFile,
    /// <summary>Dropped text, in pieces like <see cref="DropFile"/>.</summary>
    DropText,
    /// <summary>
    /// The drag from another app ended: dropped (after its DropFile/DropText events) or left the window.
    /// </summary>
    DropComplete,
    /// <summary>The window is now on another display (or, on Wayland, on its first one once shown).</summary>
    DisplayChanged,
    /// <summary>
    /// The OS switched between light and dark (<see cref="PlatformEvent.SystemTheme"/>). Sent to every window.
    /// </summary>
    SystemThemeChanged,
    /// <summary>
    /// The window was maximized or restored, or became active or inactive: what a title bar the app draws itself
    /// shows (<c>UiContext.IsMaximized</c>, <c>IsActive</c>). Sent by the host after the event that changed it.
    /// </summary>
    WindowStateChanged,
    /// <summary>
    /// The OS's reduced motion or text size changed (<c>UiContext.SystemReducedMotion</c>, <c>TextScale</c>). Sent to
    /// every window.
    /// </summary>
    SystemPreferencesChanged,
    /// <summary>
    /// The system's fonts changed and characters that had no font may have one now (a font installed while the app
    /// runs): text is laid out again. Sent as a window is activated, or as it comes to rest, when it happened.
    /// </summary>
    FontsChanged,
    /// <summary>
    /// A finger touched the screen at (X, Y), the first while none was down; others are left out. The host turns
    /// touches into taps (clicks) and pans (scrolls) with <c>TouchGestures</c>; platforms send no pointer events for
    /// the touch.
    /// </summary>
    TouchDown,
    /// <summary>The finger moved to (X, Y).</summary>
    TouchMove,
    /// <summary>The finger was lifted at (X, Y).</summary>
    TouchUp,
    /// <summary>The touch was taken away (by the system, for a gesture of its own): nothing it began happens.</summary>
    TouchCancel,
}

[Flags]
public enum KeyModifiers : byte
{
    None = 0,
    Shift = 1,
    Ctrl = 2,
    Alt = 4,
    /// <summary>The Windows key, or Command on a Mac.</summary>
    Meta = 8,
}

/// <summary>
/// Which mouse button. <see cref="Back"/> and <see cref="Forward"/> are the side buttons (X1, X2): a press on one comes
/// to the page as the key <see cref="Keys.BrowserBack"/> or <see cref="Keys.BrowserForward"/>, so one shortcut takes
/// both, as a browser goes back on either.
/// </summary>
public enum PointerButton : byte { None = 0, Left = 1, Middle = 2, Right = 3, Back = 4, Forward = 5 }

/// <summary>Platform-neutral input/window event. Pointer coordinates are logical pixels.</summary>
public struct PlatformEvent
{
    public PlatformEventKind Kind;
    /// <summary>
    /// The window the event belongs to (0: none, or the only one). Hosts with several windows route by it.
    /// </summary>
    public uint WindowId;
    public PointerButton Button;
    public bool Repeat;
    public float X;
    public float Y;
    public int Width;
    public int Height;
    public float Scale;
    /// <summary>
    /// Resized and Exposed: physical px of transparent margin round the window on each side, part of its surface,
    /// where a window with its own frame draws its shadow. <see cref="Width"/> and <see cref="Height"/> are the
    /// window's.
    /// </summary>
    public int Inset;
    /// <summary>Platform key code (SDL keycode for the SDL backend; letters are lower-case ASCII).</summary>
    public int Key;
    public KeyModifiers Modifiers;
    /// <summary>
    /// KeyDown and KeyUp: where the key is on the keyboard, as the system numbers it (an evdev code on Linux), whatever
    /// the layout makes of it; 0 where not known.
    /// </summary>
    public uint ScanCode;
    public float DeltaX;
    public float DeltaY;
    /// <summary>When the OS produced the event, as a <see cref="System.Diagnostics.Stopwatch"/> timestamp.</summary>
    public long Timestamp;
    /// <summary>Click count of a <see cref="PlatformEventKind.PointerDown"/> (2 = double click, 3 = triple).</summary>
    public byte Clicks;
    /// <summary>
    /// Cursor inside a <see cref="PlatformEventKind.TextEditing"/> composition (UTF-16 index; -1 = at its end).
    /// </summary>
    public int EditCursor;
    /// <summary>
    /// For <see cref="PlatformEventKind.DropFile"/>/<see cref="PlatformEventKind.DropText"/>: more of the same item
    /// follows in the next event.
    /// </summary>
    public bool Continued;
    /// <summary>For <see cref="PlatformEventKind.SystemThemeChanged"/>: the OS's preference now.</summary>
    public UI.SystemTheme SystemTheme;
    /// <summary>For <see cref="PlatformEventKind.CloseRequested"/>: who asks.</summary>
    public CloseReason CloseReason;

    /// <summary>
    /// Characters carried inline, so text events allocate nothing. Longer commits arrive as several events.
    /// </summary>
    public const int MaxText = 64;
    public EventText Text;
    public int TextLength;

    [InlineArray(MaxText)]
    public struct EventText { private char _c; }

    /// <summary>
    /// The text of a <see cref="PlatformEventKind.TextInput"/>/<see cref="PlatformEventKind.TextEditing"/> event.
    /// </summary>
    public static ReadOnlySpan<char> GetText(in PlatformEvent input) =>
        ((ReadOnlySpan<char>)input.Text)[..input.TextLength];

    /// <summary>
    /// Copies up to <see cref="MaxText"/> characters in (not splitting a surrogate pair); returns how many were taken.
    /// </summary>
    public int SetText(ReadOnlySpan<char> text)
    {
        int count = Math.Min(text.Length, MaxText);
        if (count < text.Length && count > 0 && char.IsHighSurrogate(text[count - 1]))
        {
            count--;
        }

        text[..count].CopyTo(Text);
        TextLength = count;
        return count;
    }
}

/// <summary>
/// Text input services of the window (main thread): IME on/off, where the IME's candidate window goes,
/// and the clipboard.
/// </summary>
public interface ITextInputHost
{
    /// <summary>
    /// Starts delivering <see cref="PlatformEventKind.TextInput"/>/<see cref="PlatformEventKind.TextEditing"/> (and
    /// shows an on-screen keyboard where there is one).
    /// </summary>
    void StartTextInput();
    void StopTextInput();
    /// <summary>
    /// The focused field's area and the caret's x offset in it, in logical px: the IME puts its candidate window there.
    /// </summary>
    void SetTextInputArea(RectF area, float caretX);
    void SetClipboardText(ReadOnlySpan<char> text);
    /// <summary>
    /// Reads the clipboard into <paramref name="buffer"/> (grown if needed); returns the length, 0 if empty.
    /// </summary>
    int GetClipboardText(ref char[] buffer);
    /// <summary>
    /// Puts plain text and HTML on the clipboard together (apps that read HTML take it, others the text).
    /// </summary>
    void SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html) => SetClipboardText(text);
    /// <summary>
    /// Reads HTML from the clipboard into <paramref name="buffer"/>; returns the length, 0 when there is none.
    /// </summary>
    int GetClipboardHtml(ref char[] buffer) => 0;
    /// <summary>The paths of the files on the clipboard, copied in a file manager; empty with none.</summary>
    IReadOnlyList<string> GetClipboardFiles() => [];
    /// <summary>
    /// The picture on the clipboard as an image file's bytes, a PNG where the clipboard has one; null when it has no
    /// picture.
    /// </summary>
    byte[]? GetClipboardImage() => null;
    /// <summary>
    /// Offers <paramref name="text"/> as the primary selection, the text a middle click pastes on Linux: what was last
    /// selected, in this app or another. Nothing where there is none (Windows, macOS).
    /// </summary>
    void SetPrimarySelection(ReadOnlySpan<char> text) { }
    /// <summary>
    /// Reads the primary selection into <paramref name="buffer"/> (grown if needed); returns the length, 0 if empty.
    /// </summary>
    int GetPrimarySelection(ref char[] buffer) => 0;
    /// <summary>The pointer's shape over the window.</summary>
    void SetCursor(PointerCursor cursor) { }
}

/// <summary>Shapes of the mouse pointer.</summary>
public enum PointerCursor : byte
{
    Default,
    /// <summary>An I-beam, over text that can be edited.</summary>
    Text,
    /// <summary>Left and right arrows: over a divider or column edge that moves sideways.</summary>
    ResizeHorizontal,
    /// <summary>Up and down arrows: over a divider that moves up and down.</summary>
    ResizeVertical,
    /// <summary>A pointing hand, over a link or something that acts on a click.</summary>
    Pointer,
    /// <summary>
    /// An open hand, over something that can be picked up and dragged (the pointing hand where the system has none).
    /// </summary>
    Grab,
    /// <summary>A closed hand, while something is dragged (the move arrows where the system has none).</summary>
    Grabbing,
    /// <summary>Arrows in four directions: something moves freely.</summary>
    Move,
    /// <summary>A crosshair, for picking a point precisely.</summary>
    Crosshair,
    /// <summary>A circle with a slash: this can't be done here.</summary>
    NotAllowed,
    /// <summary>Arrows from top left to bottom right.</summary>
    ResizeDiagonalDown,
    /// <summary>Arrows from bottom left to top right.</summary>
    ResizeDiagonalUp,
    /// <summary>Busy: the app can't take input now.</summary>
    Wait,
    /// <summary>Working in the background: the app still takes input.</summary>
    Progress,
}

/// <summary>
/// The key codes a page binds, as in <c>Shortcut(Keys.S, KeyModifiers.Ctrl, SaveCommand)</c>: <c>A</c> to <c>Z</c>,
/// <c>D0</c> to <c>D9</c>, <c>F1</c> to <c>F12</c>, the named keys, and the punctuation keys by what each types
/// without Shift (<see cref="EqualsSign"/>, <see cref="LeftBracket"/>). A printable key's code is its character.
/// </summary>
public static class Keys
{
    public const int Tab = 0x09;
    public const int Enter = 0x0D;
    public const int Escape = 0x1B;
    public const int Space = 0x20;
    public const int Backspace = 0x08;
    public const int Delete = 0x7F;
    public const int KeypadEnter = (1 << 30) | 88;

    // Non-printable keys: SDL scancode | 1 << 30.
    private const int Mask = 1 << 30;
    public const int Right = Mask | 79;
    public const int Left = Mask | 80;
    public const int Down = Mask | 81;
    public const int Up = Mask | 82;
    public const int Home = Mask | 74;
    public const int PageUp = Mask | 75;
    public const int End = Mask | 77;
    public const int PageDown = Mask | 78;
    public const int Insert = Mask | 73;
    public const int F1 = Mask | 58, F2 = Mask | 59, F3 = Mask | 60, F4 = Mask | 61, F5 = Mask | 62, F6 = Mask | 63;
    public const int F7 = Mask | 64, F8 = Mask | 65, F9 = Mask | 66, F10 = Mask | 67, F11 = Mask | 68, F12 = Mask | 69;
    /// <summary>The context-menu key on PC keyboards (SDL "Application").</summary>
    public const int Application = Mask | 101;
    /// <summary>The Menu key some keyboards have instead (SDL "Menu").</summary>
    public const int Menu = Mask | 118;
    /// <summary>
    /// The Back and Forward keys of keyboards that have them (SDL "AC Back", "AC Forward"); a mouse's side buttons
    /// come as these too.
    /// </summary>
    public const int BrowserBack = Mask | 282, BrowserForward = Mask | 283;

    /// <summary>A key that goes back or forward: one a focused text field leaves to the page's shortcuts.</summary>
    public static bool IsBrowserKey(int key) => key is BrowserBack or BrowserForward;

    // Letters and digits are their lower-case ASCII codes, whatever Shift or the keyboard layout.
    public const int A = 'a', B = 'b', C = 'c', D = 'd', E = 'e', F = 'f', G = 'g', H = 'h', I = 'i';
    public const int J = 'j', K = 'k', L = 'l', M = 'm', N = 'n', O = 'o', P = 'p', Q = 'q', R = 'r';
    public const int S = 's', T = 't', U = 'u', V = 'v', W = 'w', X = 'x', Y = 'y', Z = 'z';

    // The punctuation keys, as the character each types unshifted on the layout in use (a char works as well):
    // Ctrl+[ and Ctrl+], Ctrl+/ for a comment, Ctrl+, for settings.
    public const int Comma = ',', Period = '.', Slash = '/', Backslash = '\\', Semicolon = ';', Quote = '\'';
    public const int LeftBracket = '[', RightBracket = ']', Minus = '-', EqualsSign = '=', Backquote = '`';

    /// <summary>
    /// Every type has an <c>Equals</c>, which <c>Keys.Equals</c> would otherwise find: an error about a method group.
    /// </summary>
    [Obsolete("The = key is Keys.EqualsSign", error: true)]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public new const int Equals = EqualsSign;

    public const int D0 = '0', D1 = '1', D2 = '2', D3 = '3', D4 = '4', D5 = '5', D6 = '6', D7 = '7', D8 = '8', D9 = '9';

    /// <summary>True for F1–F12.</summary>
    public static bool IsFunctionKey(int key) => key is >= F1 and <= F12;

    /// <summary>Shift, Ctrl, Alt or the Windows or Command key, left or right, pressed on its own.</summary>
    public static bool IsModifier(int key) => key is >= (Mask | 224) and <= (Mask | 231);

    /// <summary>
    /// The keys that move the focus between elements, and so bring back the focus ring a click hid: the arrows, Home,
    /// End, PageUp and PageDown (but not while a text field has the focus, where they move its caret), F6 between
    /// areas, F10 and Alt on its own for the menus, and the Menu key. Tab is one where it moves the focus, not where an
    /// editor binds it to indent. Typing, editing and shortcuts aren't, as Windows keeps its focus cues hidden.
    /// </summary>
    public static bool IsNavigation(int key) =>
        key is Up or Down or Left or Right or Home or End or PageUp or PageDown or F6 or F10 or Application or Menu
            or (Mask | 226) or (Mask | 230); // the left and right Alt

    /// <summary>A short English name for a key code: "S", "F5", "Delete", "PageUp", "/".</summary>
    public static string Name(int key) => key switch
    {
        Tab => "Tab",
        Enter => "Enter",
        Escape => "Escape",
        Space => "Space",
        Backspace => "Backspace",
        Delete => "Delete",
        KeypadEnter => "Enter",
        Insert => "Insert",
        Right => "Right",
        Left => "Left",
        Down => "Down",
        Up => "Up",
        Home => "Home",
        End => "End",
        PageUp => "PageUp",
        PageDown => "PageDown",
        Application or Menu => "Menu",
        BrowserBack => "BrowserBack",
        BrowserForward => "BrowserForward",
        >= F1 and <= F12 => "F" + (key - F1 + 1),
        >= 'a' and <= 'z' => ((char)(key - 32)).ToString(),
        > 0x20 and < 0x7F => ((char)key).ToString(),
        _ => $"0x{key:X}",
    };
}

/// <summary>
/// A key with modifiers, for <c>Shortcut(...)</c>: "Ctrl+S" is <c>new KeyChord(Keys.S, KeyModifiers.Ctrl)</c>.
/// Matches a key press with exactly these modifiers.
/// </summary>
public readonly record struct KeyChord(int Key, KeyModifiers Modifiers = KeyModifiers.None)
{
    public bool IsNone => Key == 0;

    public bool Matches(int key, KeyModifiers modifiers) => Key != 0 && key == Key && modifiers == Modifiers;

    /// <summary>
    /// "Ctrl+Shift+S", on a Mac "⇧⌘S": for a menu row or a tooltip. Allocates; keep the result.
    /// </summary>
    public override string ToString()
    {
        if (Key == 0)
        {
            return "";
        }

        if (MacStyle)
        {
            Span<char> signs = stackalloc char[MacLength];
            return new string(signs[..FormatMac(signs)]);
        }

        string text = "";
        if ((Modifiers & KeyModifiers.Ctrl) != 0)
        {
            text += "Ctrl+";
        }

        if ((Modifiers & KeyModifiers.Alt) != 0)
        {
            text += "Alt+";
        }

        if ((Modifiers & KeyModifiers.Shift) != 0)
        {
            text += "Shift+";
        }

        if ((Modifiers & KeyModifiers.Meta) != 0)
        {
            text += "Super+";
        }

        return text + Keys.Name(Key);
    }

    /// <summary>
    /// Writes "Ctrl+Shift+S", on a Mac "⇧⌘S", into <paramref name="destination"/> without allocating (32 chars is
    /// always enough) and returns its length: for menu rows.
    /// </summary>
    public int Format(Span<char> destination)
    {
        if (Key == 0)
        {
            return 0;
        }

        // A key alone with no sign of its own is the same either way, and is written here for the Mac's too.
        if (MacStyle && (Modifiers != KeyModifiers.None || MacKeySign(Key) != null))
        {
            return FormatMac(destination);
        }

        int length = 0;
        if ((Modifiers & KeyModifiers.Ctrl) != 0)
        {
            length = Append(destination, length, "Ctrl+");
        }

        if ((Modifiers & KeyModifiers.Alt) != 0)
        {
            length = Append(destination, length, "Alt+");
        }

        if ((Modifiers & KeyModifiers.Shift) != 0)
        {
            length = Append(destination, length, "Shift+");
        }

        if ((Modifiers & KeyModifiers.Meta) != 0)
        {
            length = Append(destination, length, "Super+");
        }

        switch (Key)
        {
            case >= Keys.F1 and <= Keys.F12:
                destination[length++] = 'F';
                int number = Key - Keys.F1 + 1;
                if (number >= 10)
                {
                    destination[length++] = '1';
                }

                destination[length++] = (char)('0' + (number % 10));
                return length;
            case >= 'a' and <= 'z':
                destination[length++] = (char)(Key - 32);
                return length;
            case > 0x20 and < 0x7F and not Keys.Delete:
                destination[length++] = (char)Key;
                return length;
            default:
                return Append(destination, length, Keys.Name(Key)); // the named keys are literals: no allocation
        }
    }

    /// <summary>
    /// Whether keys are a Mac's: shortcuts shown as "⇧⌘S", and a text field's ⌥ and ⌘ arrows. On a Mac, but in a
    /// test that asked for a PC's.
    /// </summary>
    public static bool MacStyle => OperatingSystem.IsMacOS() && !CtrlStyleOnMac;

    /// <summary>Set by a test run on a Mac, whose keys, pictures and text are a PC's.</summary>
    internal static bool CtrlStyleOnMac { get; set; }

    // The most a Mac chord takes: four signs and the longest key name.
    private const int MacLength = 32;

    /// <summary>
    /// A Mac's way, which <see cref="Format"/> takes there: the signs in the Mac's order, ⌃⌥⇧⌘, with no "+", and
    /// signs for the keys that have them, "⇧⌘S" and "⌘↩". ⌘ is Ctrl, as a Mac's window reports it, and ⌃ Meta.
    /// </summary>
    internal int FormatMac(Span<char> destination)
    {
        if (Key == 0)
        {
            return 0;
        }

        int length = 0;
        foreach (KeyModifiers modifier in MacOrder)
        {
            if ((Modifiers & modifier) != 0)
            {
                length = Append(destination, length, MacModifierName(modifier));
            }
        }

        string? sign = MacKeySign(Key);
        if (sign != null)
        {
            return Append(destination, length, sign);
        }

        return length + new KeyChord(Key).Format(destination[length..]);
    }

    /// <summary>The modifiers in the order a Mac shows them: ⌃ ⌥ ⇧ ⌘.</summary>
    internal static ReadOnlySpan<KeyModifiers> MacOrder =>
        [KeyModifiers.Meta, KeyModifiers.Alt, KeyModifiers.Shift, KeyModifiers.Ctrl];

    /// <summary>A modifier's sign on a Mac: ⌘ for Ctrl, ⌃ for Meta, ⌥ for Alt and ⇧ for Shift.</summary>
    internal static string MacModifierName(KeyModifiers modifier) => modifier switch
    {
        KeyModifiers.Ctrl => "⌘",
        KeyModifiers.Alt => "⌥",
        KeyModifiers.Shift => "⇧",
        _ => "⌃",
    };

    // The keys a Mac's menus show as a sign; null for the rest, which show their names.
    private static string? MacKeySign(int key) => key switch
    {
        Keys.Enter or Keys.KeypadEnter => "↩",
        Keys.Backspace => "⌫",
        Keys.Delete => "⌦",
        Keys.Escape => "⎋",
        Keys.Tab => "⇥",
        Keys.Left => "←",
        Keys.Right => "→",
        Keys.Up => "↑",
        Keys.Down => "↓",
        Keys.PageUp => "⇞",
        Keys.PageDown => "⇟",
        Keys.Home => "↖",
        Keys.End => "↘",
        _ => null,
    };

    private static int Append(Span<char> destination, int at, string text)
    {
        text.AsSpan().CopyTo(destination[at..]);
        return at + text.Length;
    }

    /// <summary>GTK accelerator syntax, as AT-SPI reports key bindings: "&lt;Control&gt;&lt;Shift&gt;s".</summary>
    public string ToAccelerator()
    {
        if (Key == 0)
        {
            return "";
        }

        string text = "";
        if ((Modifiers & KeyModifiers.Ctrl) != 0)
        {
            text += "<Control>";
        }

        if ((Modifiers & KeyModifiers.Alt) != 0)
        {
            text += "<Alt>";
        }

        if ((Modifiers & KeyModifiers.Shift) != 0)
        {
            text += "<Shift>";
        }

        if ((Modifiers & KeyModifiers.Meta) != 0)
        {
            text += "<Super>";
        }

        string name = Key switch
        {
            >= 'a' and <= 'z' or >= '0' and <= '9' => ((char)Key).ToString(),
            Keys.Enter or Keys.KeypadEnter => "Return",
            Keys.Escape => "Escape",
            Keys.Tab => "Tab",
            Keys.Space => "space",
            Keys.Backspace => "BackSpace",
            Keys.PageUp => "Page_Up",
            Keys.PageDown => "Page_Down",
            Keys.Application or Keys.Menu => "Menu",
            Keys.BrowserBack => "XF86Back",
            Keys.BrowserForward => "XF86Forward",
            _ => Keys.Name(Key),
        };
        return text + name;
    }
}
