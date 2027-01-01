using System.Text;

namespace CushtyUI.Platform.Linux;

/// <summary>
/// The text keys type, for Wayland's windows and X11's: each key's own, or what a sequence of them writes (a dead key
/// and a letter, the Compose key and two more), from the compose table of the user's language.
/// </summary>
internal sealed unsafe class KeyText
{
    /// <summary>The most characters a key types: a table's result is at most 255 bytes of UTF-8.</summary>
    public const int MaxLength = 255;

    private static KeyText? s_default;

    /// <summary>The user's language's, its table read at the first key typed in a field.</summary>
    public static KeyText Default => s_default ??= new KeyText(LocaleOf(Environment.GetEnvironmentVariable));

    /// <summary>Forgets a sequence not finished: the keyboard went to another field or window.</summary>
    public static void ForgetSequence() => s_default?.Reset();

    private readonly nint _compose; // 0: no table, and each key types its own text

    public KeyText(string locale)
    {
        try
        {
            nint context = Xkb.xkb_context_new(0);
            if (context == 0)
            {
                return;
            }

            const int Critical = 10;
            Xkb.xkb_context_set_log_level(context, Critical); // a language with no table is no error
            nint table;
            fixed (byte* name = Encoding.UTF8.GetBytes(locale + '\0'))
            {
                table = Xkb.xkb_compose_table_new_from_locale(context, name, 0);
            }

            if (table != 0)
            {
                _compose = Xkb.xkb_compose_state_new(table, 0);
                Xkb.xkb_compose_table_unref(table); // the state keeps it
            }

            Xkb.xkb_context_unref(context);
        }
        catch (TypeLoadException)
        {
            // no libxkbcommon, or one older than its compose calls
        }
    }

    /// <summary>The locale the user's keys are read by, as libc picks it for characters.</summary>
    public static string LocaleOf(Func<string, string?> variable)
    {
        foreach (string name in (ReadOnlySpan<string>)["LC_ALL", "LC_CTYPE", "LANG"])
        {
            if (variable(name) is { Length: > 0 } locale)
            {
                return locale;
            }
        }

        return "C";
    }

    private void Reset()
    {
        if (_compose != 0)
        {
            Xkb.xkb_compose_state_reset(_compose);
        }
    }

    /// <summary>
    /// The text a key going down types, into <paramref name="text"/> (<see cref="MaxLength"/> long), and its length:
    /// 0 for a key that types none, a <paramref name="shortcut"/>'s, or one within a sequence.
    /// </summary>
    public int Read(nint state, uint key, bool shortcut, bool repeat, Span<char> text)
    {
        bool composed = false;
        if (_compose != 0)
        {
            // A modifier isn't accepted, and leaves the sequence as it was.
            const int Accepted = 1, Nothing = 0, Composed = 2;
            bool accepted = !repeat
                && Xkb.xkb_compose_state_feed(_compose, Xkb.xkb_state_key_get_one_sym(state, key)) == Accepted;
            if (shortcut && accepted)
            {
                Reset();
            }

            int status = Xkb.xkb_compose_state_get_status(_compose);
            composed = accepted && status == Composed;
            if (!composed && status != Nothing && (accepted || repeat))
            {
                return 0; // within a sequence, the key that broke it, or a key of it held down
            }
        }

        if (shortcut)
        {
            return 0;
        }

        const int Size = MaxLength + 1;
        byte* utf8 = stackalloc byte[Size];
        int length = composed
            ? Xkb.xkb_compose_state_get_utf8(_compose, utf8, Size)
            : Xkb.xkb_state_key_get_utf8(state, key, utf8, Size);
        if (length <= 0 || utf8[0] < 0x20 || utf8[0] == 0x7F)
        {
            return 0;
        }

        return Encoding.UTF8.GetChars(new ReadOnlySpan<byte>(utf8, Math.Min(length, MaxLength)), text);
    }
}
