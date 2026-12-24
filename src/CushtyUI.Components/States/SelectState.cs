using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>
/// App-owned state of a <c>Select</c>: keep one instance per select and pass it on every render.
/// The select opens and closes the list itself (no message) and writes <see cref="Selected"/> when an option is
/// picked, then delivers its message.
/// </summary>
public sealed class SelectState(int selected = 0) : ControlState, IValueSource
{
    /// <summary>The closed select; an option's part is its index.</summary>
    internal const int ButtonPart = -1;

    // Typing starts over after a pause this long, in seconds.
    private const double TypingPause = 1;

    /// <summary>Index of the selected option.</summary>
    public int Selected { get; set; } = selected;

    /// <summary>The list is open.</summary>
    public bool IsOpen { get; internal set; }

    /// <summary>Closes the list (for an app that wants to, say on a shortcut).</summary>
    public void Close() => IsOpen = false;

    /// <summary>Binds the current render's options for keyboard navigation and type-ahead.</summary>
    public void BindOptions(SelectOption[] options) => Options = options;

    // The options of the last render (the app's array, not copied), for the keys that work without the list's
    // elements: Up and Down on the closed button, and type-ahead.
    internal SelectOption[] Options { get; private set; } = [];

    // Type-ahead: what has been typed, and when (a pause of a second starts over).
    private readonly char[] _typed = new char[32];
    private int _typedLength;
    private double _typedAt = double.NegativeInfinity;
    private bool _openedByKey;

    double IValueSource.Value => double.NaN;

    double IValueSource.Minimum => 0;

    double IValueSource.Maximum => 0;

    double IValueSource.Step => 0;

    string IValueSource.ValueText => (uint)Selected < (uint)Options.Length ? Options[Selected].Label : "";

    /// <inheritdoc/>
    protected override void OnClick(int part)
    {
        if (part != ButtonPart)
        {
            Pick(part);
            return;
        }

        IsOpen = !IsOpen;
        _openedByKey = ClickedByKey;
        Redraw();
    }

    /// <inheritdoc/>
    protected override void OnDismiss()
    {
        IsOpen = false;
        Redraw();
    }

    // The selected option is brought into view, and focused when the keyboard opened the list.
    /// <inheritdoc/>
    protected override void OnOpened()
    {
        bool usable = (uint)Selected < (uint)Options.Length && !Options[Selected].Disabled;
        int option = usable ? Selected : NextEnabled(-1, +1);
        if (option < 0)
        {
            return;
        }

        if (_openedByKey)
        {
            FocusPart(option);
        }
        else
        {
            RevealPart(option);
        }
    }

    // A page may bind the keys of a closed select for itself, so it has them first.
    /// <inheritdoc/>
    protected override bool OnUnusedKey(int key, KeyModifiers modifiers)
    {
        bool alt = (modifiers & KeyModifiers.Alt) != 0;
        bool plain = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta)) == 0;
        if (IsOpen)
        {
            return OpenKey(key, alt, plain, (modifiers & KeyModifiers.Shift) != 0);
        }

        return FocusedPart == ButtonPart && ClosedKey(key, alt, plain);
    }

    // Space, Enter, Alt+Down and Alt+Up open the list; Up, Down, Home and End change the value.
    private bool ClosedKey(int key, bool alt, bool plain)
    {
        bool opens = plain ? key is Keys.Enter or Keys.Space : alt && key is Keys.Down or Keys.Up;
        if (opens)
        {
            IsOpen = true;
            _openedByKey = true;
            Redraw();
            return true;
        }

        if (!plain || !IsMove(key))
        {
            return false;
        }

        int target = key switch
        {
            Keys.Down => NextEnabled(Selected, +1),
            Keys.Up => NextEnabled(Selected, -1),
            _ => EndOption(last: key == Keys.End),
        };
        if (target >= 0 && target != Selected)
        {
            Selected = target;
            Send();
        }

        return true;
    }

    // Enter and Space pick the focused option, Alt+Up closes, the arrows, Home, End and Tab move, and typing the start
    // of a label goes to it. Opened with the pointer, nothing in the list has the focus yet: Up and Down go on from the
    // value, as they would had a key opened it.
    private bool OpenKey(int key, bool alt, bool plain, bool shift)
    {
        int focused = FocusedPart is >= 0 and int part ? part : -1;
        if (alt && key == Keys.Up)
        {
            CloseToButton();
            return true;
        }

        if (!plain)
        {
            return false;
        }

        switch (key)
        {
            case Keys.Enter or Keys.Space:
                CloseToButton();
                if (focused >= 0)
                {
                    Pick(focused);
                }

                return true;
            case Keys.Down or Keys.Up:
                MoveFocus(focused, key == Keys.Down ? +1 : -1);
                return true;
            case Keys.Home or Keys.End:
                FocusOption(EndOption(last: key == Keys.End));
                return true;
            case Keys.Tab:
                FocusOption(EndOption(last: shift)); // into the list; in it, Tab stays there by itself
                return true;
            case > 0x20 and < 0x7F: // printable keys are ASCII codes
                TypeAhead((char)key, focused);
                return true;
            default:
                return false;
        }
    }

    private static bool IsMove(int key) => key is Keys.Up or Keys.Down or Keys.Home or Keys.End;

    private int EndOption(bool last) => last ? NextEnabled(Options.Length, -1) : NextEnabled(-1, +1);

    // To the next option, round from one end to the other once the focus is in the list.
    private void MoveFocus(int focused, int step)
    {
        int from = focused >= 0 ? focused : Selected;
        int to = NextEnabled(from, step);
        if (to < 0)
        {
            to = focused >= 0 ? EndOption(last: step < 0) : Selected;
        }

        FocusOption(to);
    }

    private void FocusOption(int option)
    {
        if (option >= 0)
        {
            FocusPart(option);
        }
    }

    // The focus, if a key was used in the list, goes back to the select.
    private void CloseToButton()
    {
        if (FocusedPart >= 0)
        {
            FocusMainPart();
        }

        IsOpen = false;
        Redraw();
    }

    private void Pick(int option)
    {
        IsOpen = false;
        Redraw();
        if (Selected != option)
        {
            Selected = option;
            Send();
        }
    }

    private int NextEnabled(int from, int step)
    {
        for (int i = from + step; i >= 0 && i < Options.Length; i += step)
        {
            if (!Options[i].Disabled)
            {
                return i;
            }
        }

        return -1;
    }

    // Goes to the next option whose label starts with what was typed lately. The same letter again goes round the
    // options starting with it.
    private void TypeAhead(char letter, int focused)
    {
        if (Now - _typedAt > TypingPause || _typedLength == _typed.Length)
        {
            _typedLength = 0;
        }

        _typedAt = Now;
        _typed[_typedLength++] = letter;
        ReadOnlySpan<char> typed = _typed.AsSpan(0, _typedLength);
        bool repeated = true;
        for (int i = 1; i < typed.Length; i++)
        {
            repeated &= char.ToLowerInvariant(typed[i]) == char.ToLowerInvariant(typed[0]);
        }

        if (repeated)
        {
            typed = typed[..1];
        }

        int current = focused >= 0 ? focused : Selected;
        int start = repeated ? current + 1 : current;
        for (int step = 0; step < Options.Length; step++)
        {
            int option = (((start + step) % Options.Length) + Options.Length) % Options.Length;
            if (!Options[option].Disabled
                && Options[option].Label.AsSpan().StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            {
                FocusPart(option);
                return;
            }
        }
    }
}

/// <summary>One option of a <c>Select</c>: a label, optionally a second line and an icon.</summary>
public readonly record struct SelectOption(
    string Label,
    string? Secondary = null,
    VectorPath? Icon = null,
    bool Disabled = false)
{
    /// <summary>A plain string is an option with that label.</summary>
    public static implicit operator SelectOption(string label) => new(label);
}
