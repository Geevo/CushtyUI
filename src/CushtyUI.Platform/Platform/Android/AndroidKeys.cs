using static CushtyUI.Platform.Android.AndroidNative;

namespace CushtyUI.Platform.Android;

/// <summary>
/// Android's key codes as the app's keys. A TV's remote has a D-pad, a centre button and Back: the D-pad is the arrows,
/// which move the focus by direction in a window used with a remote, the centre button is Enter and Back is Escape.
/// A keyboard's keys are themselves.
/// </summary>
internal static class AndroidKeys
{
    // AKEYCODE_*, from the NDK's keycodes.h.
    private const int Back = 4, D0 = 7, D9 = 16, DpadUp = 19, DpadDown = 20, DpadLeft = 21, DpadRight = 22;
    private const int DpadCenter = 23, A = 29, Z = 54, TabKey = 61, SpaceKey = 62, EnterKey = 66, Del = 67;
    private const int MenuKey = 82, PageUpKey = 92, PageDownKey = 93, ButtonA = 96, ButtonB = 97, ButtonSelect = 109;
    private const int EscapeKey = 111, ForwardDel = 112, MoveHome = 122, MoveEnd = 123, NumpadEnter = 160;
    private const int CutKey = 277, CopyKey = 278, PasteKey = 279;

    /// <summary>
    /// The app's key and modifiers for Android's <paramref name="code"/>; false for one it has none for.
    /// </summary>
    public static bool Map(int code, int meta, out int key, out KeyModifiers modifiers)
    {
        modifiers = Modifiers(meta);
        if (code is CutKey or CopyKey or PasteKey)
        {
            // A keyboard's own cut, copy and paste keys: the shortcuts they stand for.
            modifiers |= KeyModifiers.Ctrl;
            key = code switch
            {
                CutKey => 'x',
                CopyKey => 'c',
                _ => 'v',
            };
            return true;
        }

        key = code switch
        {
            DpadDown => Keys.Down,
            DpadUp => Keys.Up,
            DpadLeft => Keys.Left,
            DpadRight => Keys.Right,
            DpadCenter or EnterKey or NumpadEnter or ButtonA or ButtonSelect => Keys.Enter,
            Back or EscapeKey or ButtonB => Keys.Escape,
            TabKey => Keys.Tab,
            SpaceKey => Keys.Space,
            Del => Keys.Backspace,
            ForwardDel => Keys.Delete,
            MenuKey => Keys.Menu,
            PageUpKey => Keys.PageUp,
            PageDownKey => Keys.PageDown,
            MoveHome => Keys.Home,
            MoveEnd => Keys.End,
            >= A and <= Z => 'a' + (code - A),
            >= D0 and <= D9 => '0' + (code - D0),
            _ => 0,
        };
        return key != 0;
    }

    private static KeyModifiers Modifiers(int meta)
    {
        var modifiers = KeyModifiers.None;
        if ((meta & MetaShiftOn) != 0)
        {
            modifiers |= KeyModifiers.Shift;
        }

        if ((meta & MetaCtrlOn) != 0)
        {
            modifiers |= KeyModifiers.Ctrl;
        }

        if ((meta & MetaAltOn) != 0)
        {
            modifiers |= KeyModifiers.Alt;
        }

        return modifiers;
    }
}
