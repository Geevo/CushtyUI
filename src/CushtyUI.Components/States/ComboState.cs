using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>What last happened to a combo box or chip field (see <see cref="ComboState.Event"/>).</summary>
public enum ComboEvent : byte
{
    /// <summary>Nothing since it was made.</summary>
    None,
    /// <summary>The text was edited, to look up the suggestions for it if they aren't all to hand.</summary>
    Edited,
    /// <summary>
    /// A suggestion was taken: <see cref="ComboState.Picked"/> is its index, <see cref="ComboState.Value"/> its text.
    /// </summary>
    Picked,
    /// <summary>
    /// Text that isn't a suggestion was accepted (Enter, or focus leaving): <see cref="ComboState.Value"/>.
    /// </summary>
    Committed,
    /// <summary>A chip field gained a chip (the last in <see cref="ChipState.Chips"/>).</summary>
    ChipAdded,
    /// <summary>A chip field lost a chip: <see cref="ChipState.Removed"/> is its text.</summary>
    ChipRemoved,
    /// <summary>
    /// A chip field was asked for a chip it has: <see cref="ChipState.Refused"/> is its text, left in the field.
    /// </summary>
    ChipRefused,
}

/// <summary>
/// App-owned state of a <c>ComboBox</c>: keep one instance per field and pass it on every render with everything it
/// may suggest; the list shows what holds the typed text (see <see cref="Filters"/>). Typing delivers the field's
/// message with <see cref="Event"/> <see cref="ComboEvent.Edited"/> and opens the list; Down and Up move through it
/// while the text keeps the focus, and Enter or a click takes a suggestion into the text. Escape closes the list; with
/// it closed it is the page's, if the page binds it or the field is in a dialog, and clears the text if not.
/// </summary>
/// <param name="mustMatch">The text must be one of the suggestions: other text is put back on Enter or leaving.</param>
public class ComboState(bool mustMatch = false) : ControlState, IValueSource
{
    /// <summary>Most suggestions the list shows before it scrolls.</summary>
    internal const int VisibleRows = 8;

    /// <summary>The text being typed.</summary>
    public TextEditor Editor { get; } = new();

    /// <summary>Only a suggestion can be accepted; other text goes back to <see cref="Value"/>.</summary>
    public bool MustMatch { get; set; } = mustMatch;

    /// <summary>
    /// Whether the list shows only the suggestions that hold the typed text, in either case, and in a chip field leaves
    /// out those that are chips already: on, unless the app chooses them itself (a server's answer, a looser match).
    /// Opened with the accepted text unchanged, it shows them all.
    /// </summary>
    public bool Filters { get; set; } = true;

    /// <summary>The list of suggestions is open (it shows when there are any).</summary>
    public bool IsOpen { get; internal set; }

    /// <summary>The suggestion the keyboard is on (Enter takes it), or -1 while the keys are in the text.</summary>
    public int Active { get; internal set; } = -1;

    /// <summary>What happened last.</summary>
    public ComboEvent Event { get; internal set; }

    /// <summary>
    /// The index, in the suggestions the app gave, of the one last taken; -1 for free text.
    /// </summary>
    public int Picked { get; internal set; } = -1;

    /// <summary>The accepted text: the last suggestion taken or free text committed.</summary>
    public string Value { get; private set; } = "";

    /// <summary>Closes the list.</summary>
    public void Close()
    {
        IsOpen = false;
        Active = -1;
    }

    /// <summary>Sets the text and the accepted value, without an event.</summary>
    public void SetValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Value = value;
        Editor.SetText(value);
        Picked = -1;
    }

    // The suggestions of the last render (the app's list, not copied), and how many rows of them the list shows.
    internal IReadOnlyList<string> Suggestions = [];
    internal int Count;

    // Which suggestion each row of the list is, while it leaves some out.
    private int[] _rows = [];
    private bool _filtered;

    /// <summary>Binds the current render's suggestions and clamps <see cref="Active"/>.</summary>
    public void BindSuggestions(IReadOnlyList<string> suggestions)
    {
        Suggestions = suggestions;
        ChooseRows();
        if (Active >= Count)
        {
            Active = Count - 1;
        }
    }

    // The suggestion a row of the list shows, as an index into the app's.
    internal int SuggestionAt(int row) => _filtered && (uint)row < (uint)Count ? _rows[row] : row;

    internal string Suggestion(int index) => (uint)index < (uint)Suggestions.Count ? Suggestions[index] : "";

    // The rows the open list shows. A closed one's aren't worked out: opening it does.
    private void ChooseRows()
    {
        Count = Suggestions.Count;
        _filtered = Filters && IsOpen;
        if (!_filtered)
        {
            return;
        }

        if (_rows.Length < Count)
        {
            _rows = new int[Math.Max(Count, _rows.Length * 2)];
        }

        ReadOnlySpan<char> typed = Editor.Text.SequenceEqual(Value) ? default : Editor.Text.Trim();
        int rows = 0;
        for (int i = 0; i < Count; i++)
        {
            string suggestion = Suggestions[i];
            if (suggestion.AsSpan().Contains(typed, StringComparison.OrdinalIgnoreCase) && Offers(suggestion))
            {
                _rows[rows++] = i;
            }
        }

        Count = rows;
    }

    // Whether a suggestion that holds the text is worth showing.
    private protected virtual bool Offers(string suggestion) => true;

    // Opens a closed list. An open one's rows stay as drawn until the next render, for a click on what is on screen.
    private void OpenList()
    {
        if (!IsOpen)
        {
            IsOpen = true;
            ChooseRows();
        }
    }

    // The suggestion that is the text (ignoring case), or -1.
    internal int MatchIndex()
    {
        ReadOnlySpan<char> text = Editor.Text;
        for (int i = 0; i < Suggestions.Count; i++)
        {
            if (text.Equals(Suggestions[i], StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    // Takes the suggestion at an index of the app's: in a combo box it becomes the text; a chip field makes it a chip.
    internal virtual bool Take(int index)
    {
        Close();
        string suggestion = Suggestion(index);
        Picked = index;
        Event = ComboEvent.Picked;
        Value = suggestion;
        Editor.SetText(suggestion);
        return true;
    }

    // Enter with no suggestion active, or focus leaving: free text is accepted (or, if it must match, a matching
    // suggestion is taken and anything else is put back). True if the app hears of it.
    internal virtual bool Accept()
    {
        Close();
        int match = MatchIndex();
        if (match >= 0 && (MustMatch || Editor.Text.SequenceEqual(Suggestion(match))))
        {
            if (Editor.Text.SequenceEqual(Value) && Picked == match)
            {
                return false;
            }

            return Take(match);
        }

        if (MustMatch)
        {
            if (!Editor.Text.SequenceEqual(Value))
            {
                Editor.SetText(Value);
            }

            return false;
        }

        if (Editor.Text.SequenceEqual(Value))
        {
            return false;
        }

        Value = StringOf(Editor.Text);
        Picked = -1;
        Event = ComboEvent.Committed;
        return true;
    }

    double IValueSource.Value => double.NaN;

    double IValueSource.Minimum => 0;

    double IValueSource.Maximum => 0;

    double IValueSource.Step => 0;

    string IValueSource.ValueText => Editor.Text.ToString();

    /// <summary>The list shows.</summary>
    internal bool ListShows => IsOpen && Count > 0;

    // The text was edited: the list opens, on what holds the new text.
    /// <inheritdoc/>
    protected override void OnEdited()
    {
        OpenList();
        Active = -1;
        Event = ComboEvent.Edited;
        Redraw();
        Send();
    }

    // Focus leaving accepts the text.
    /// <inheritdoc/>
    protected override void OnFocus()
    {
        if (Focused)
        {
            return;
        }

        if (Accept())
        {
            Send();
        }

        Redraw();
    }

    /// <inheritdoc/>
    protected override void OnPressOutside()
    {
        if (IsOpen)
        {
            Close();
            Redraw();
        }
    }

    // A screen reader opens and closes the list, as Alt+Down and Alt+Up do.
    /// <inheritdoc/>
    protected override bool OnExpand(int? part, bool expand)
    {
        if (IsOpen == expand)
        {
            return true;
        }

        if (expand)
        {
            OpenList();
        }
        else
        {
            Close();
        }

        Redraw();
        return true;
    }

    // A press on a suggestion takes it, and the text keeps the focus; so does a screen reader's click.
    /// <inheritdoc/>
    protected override bool OnPress(int part)
    {
        TakePart(part);
        return true;
    }

    /// <inheritdoc/>
    protected override void OnClick(int part) => TakePart(part);

    private protected virtual void TakePart(int part)
    {
        FocusMainPart();
        Redraw();
        if (Take(SuggestionAt(part)))
        {
            Send();
        }
    }

    // Moves the keyboard's suggestion and brings it into view, whether or not the list has made its row yet.
    private protected void MoveActive(int active, int lowest = -1)
    {
        active = Math.Clamp(active, lowest, Count - 1);
        Redraw();
        if (active == Active)
        {
            return;
        }

        Active = active;
        if (active >= 0)
        {
            RevealRow(active);
        }
    }

    // Down, Up, Page Down and Page Up in the open list.
    private protected bool MoveKey(int key, int lowest = -1)
    {
        switch (key)
        {
            case Keys.Down:
                MoveActive(Active + 1, lowest);
                return true;
            case Keys.Up:
                MoveActive(Active - 1, lowest);
                return true;
            case Keys.PageDown:
                MoveActive(Math.Max(Active, 0) + VisibleRows, lowest);
                return true;
            case Keys.PageUp:
                MoveActive(Math.Max(Active - VisibleRows, 0), lowest);
                return true;
            default:
                return false;
        }
    }

    private protected static bool IsPlain(KeyModifiers modifiers) =>
        (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta | KeyModifiers.Shift)) == 0;

    /// <inheritdoc/>
    protected override bool OnKey(int key, KeyModifiers modifiers)
    {
        bool plain = IsPlain(modifiers);
        if ((modifiers & KeyModifiers.Alt) != 0 && key is Keys.Down or Keys.Up)
        {
            return OnExpand(null, key == Keys.Down);
        }

        if (plain && ListShows && MoveKey(key))
        {
            return true;
        }

        switch (key)
        {
            case Keys.Down when plain:
                OpenList();
                MoveActive(0);
                return true;
            case Keys.Enter or Keys.KeypadEnter when plain:
                return Enter();
            case Keys.Escape when modifiers == KeyModifiers.None:
                return Escape();
            case Keys.Tab when IsOpen:
                Close();
                Redraw();
                return false;
            default:
                return false;
        }
    }

    // Takes the suggestion the keys are on, or accepts the text. With nothing to accept, Enter goes on (a dialog's
    // default button).
    private bool Enter()
    {
        Redraw();
        bool wasOpen = IsOpen;
        bool onSuggestion = ListShows && Active >= 0;
        bool changed = onSuggestion ? Take(SuggestionAt(Active)) : Accept();
        if (changed)
        {
            Send();
        }

        return changed || onSuggestion || wasOpen || KeepsEnter;
    }

    // Whether Enter stays in the field with text it didn't accept.
    private protected virtual bool KeepsEnter => false;

    // Closes the list, then empties the text, then leaves the field. A page's own Escape, or the dialog's, comes before
    // the emptying: closing a pane doesn't also wipe a value in it.
    private bool Escape()
    {
        if (IsOpen)
        {
            Close();
            Redraw();
            return true;
        }

        if (Editor.Text.IsEmpty || EscapeGoesOn)
        {
            return false;
        }

        Editor.SetText("");
        Event = ComboEvent.Edited;
        Redraw();
        Send();
        return true;
    }

    // Typed text accepted lately, so accepting the same text again (a chip removed and typed again) makes no new
    // string.
    private readonly string[] _recent = new string[16];
    private int _recentNext;

    // The text as a string: one accepted lately if it is the same, else a new one (remembered).
    internal string StringOf(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return "";
        }

        foreach (string? recent in _recent)
        {
            if (recent != null && text.SequenceEqual(recent))
            {
                return recent;
            }
        }

        string made = text.ToString();
        _recent[_recentNext] = made;
        _recentNext = (_recentNext + 1) % _recent.Length;
        return made;
    }
}

/// <summary>
/// App-owned state of a <c>ChipField</c>: the chips, and the text being typed for the next one with
/// its suggestions (as <see cref="ComboState"/>). Enter, a comma or taking a suggestion makes the text a chip;
/// Backspace in an empty text selects the last chip and again removes it; Left and Right move between chips.
/// </summary>
public sealed class ChipState : ComboState
{
    /// <summary>The chips, in order. The app may change it between renders.</summary>
    public List<string> Chips { get; } = [];

    /// <summary>The chip last refused as already there (for <see cref="ComboEvent.ChipRefused"/>).</summary>
    public string Refused { get; internal set; } = "";

    /// <summary>Whether the same chip (ignoring case) may be added twice. Off: it's refused.</summary>
    public bool AllowDuplicates { get; set; }

    // Each chip's remove button's name, "Remove <chip>" in the language shown, kept while the chip and the language
    // stay: a chip added or removed shifts the others, whose names would otherwise be made again.
    private readonly Dictionary<string, string> _removeNames = new(StringComparer.Ordinal);
    private int _removeNamesLanguage = -1;

    /// <summary>The accessible name of a chip's remove button, <c>Remove ada@cushtyui.test</c>, kept.</summary>
    public string RemoveButtonLabel(string label)
    {
        if (_removeNamesLanguage != AppLanguage.Version || _removeNames.Count > (4 * Chips.Count) + 32)
        {
            _removeNames.Clear();
            _removeNamesLanguage = AppLanguage.Version;
        }

        if (!_removeNames.TryGetValue(label, out string? name))
        {
            name = CushtyWords.RemoveItem(label).ToString();
            _removeNames[label] = name;
        }

        return name;
    }

    /// <summary>The chip last removed (for <see cref="ComboEvent.ChipRemoved"/>).</summary>
    public string Removed { get; internal set; } = "";

    private int _selectedChip = -1;
    private string? _selectedText;

    /// <summary>
    /// The chip selected by Backspace or the arrows (the next Backspace removes it), or -1. It follows its chip when
    /// the app changes <see cref="Chips"/>: with one before it removed it's one less, and with it removed, -1.
    /// </summary>
    public int SelectedChip
    {
        get
        {
            Follow();
            return _selectedChip;
        }

        internal set
        {
            _selectedChip = (uint)value < (uint)Chips.Count ? value : -1;
            _selectedText = _selectedChip >= 0 ? Chips[_selectedChip] : null;
        }
    }

    // The selected chip is known by its text: where it is now, the nearest to where it was if the list holds it twice,
    // or nowhere.
    private void Follow()
    {
        if (_selectedChip < 0)
        {
            return;
        }

        if (_selectedChip < Chips.Count && Chips[_selectedChip] == _selectedText)
        {
            return;
        }

        int found = -1;
        for (int i = 0; i < Chips.Count; i++)
        {
            bool nearer = found < 0 || Math.Abs(i - _selectedChip) < Math.Abs(found - _selectedChip);
            if (Chips[i] == _selectedText && nearer)
            {
                found = i;
            }
        }

        _selectedChip = found;
        if (found < 0)
        {
            _selectedText = null;
        }
    }

    // A chip's remove button is the part with its number below this: the suggestions are the parts from 0.
    private const int FirstRemovePart = -1;

    internal static int RemovePart(int chip) => FirstRemovePart - chip;

    private protected override bool KeepsEnter => !Editor.Text.IsEmpty;

    // One that is a chip already would be refused.
    private protected override bool Offers(string suggestion) => AllowDuplicates || !Has(suggestion, out _);

    private protected override void TakePart(int part)
    {
        if (part > FirstRemovePart)
        {
            base.TakePart(part);
            return;
        }

        FocusMainPart();
        Redraw();
        if (RemoveAt(FirstRemovePart - part))
        {
            Send();
        }
    }

    /// <inheritdoc/>
    protected override void OnEdited()
    {
        SelectedChip = -1;
        base.OnEdited();
    }

    // Each comma makes a chip of the text before it.
    /// <inheritdoc/>
    protected override bool OnTyping(ReadOnlySpan<char> text)
    {
        if (text.IndexOf(',') < 0)
        {
            return false;
        }

        bool changed = false;
        while (true)
        {
            int comma = text.IndexOf(',');
            if (comma < 0)
            {
                break;
            }

            if (comma > 0)
            {
                Editor.Insert(text[..comma]);
            }

            changed |= Accept();
            if (!Editor.Text.IsEmpty)
            {
                text = default; // it must match and doesn't: left in the text to correct
                break;
            }

            text = text[(comma + 1)..].TrimStart();
        }

        if (changed)
        {
            Send();
        }

        if (!text.IsEmpty)
        {
            Editor.Insert(text);
            OnEdited();
        }

        Redraw();
        return true;
    }

    /// <inheritdoc/>
    protected override bool OnKey(int key, KeyModifiers modifiers)
    {
        bool plain = IsPlain(modifiers);
        if (SelectedChip >= 0 && ChipKey(key, plain))
        {
            return true;
        }

        bool atStart = key switch
        {
            Keys.Backspace => Editor.Text.IsEmpty,
            Keys.Left => Editor.Caret == 0 && !Editor.HasSelection,
            _ => false,
        };
        if (!plain || !atStart || Chips.Count == 0)
        {
            return base.OnKey(key, modifiers);
        }

        SelectedChip = Chips.Count - 1;
        Close();
        Redraw();
        return true;
    }

    // Keys while a chip is selected: Backspace and Delete remove it, Left and Right move, anything else goes back to
    // the text.
    private bool ChipKey(int key, bool plain)
    {
        int chip = SelectedChip;
        Redraw();
        switch (key)
        {
            case Keys.Backspace or Keys.Delete when plain:
                if (RemoveAt(chip))
                {
                    Send();
                }

                if (key == Keys.Backspace && chip > 0)
                {
                    SelectedChip = chip - 1; // Backspace walks back through them
                }

                return true;
            case Keys.Left when plain:
                SelectedChip = Math.Max(0, chip - 1);
                return true;
            case Keys.Right when plain:
                SelectedChip = chip + 1 < Chips.Count ? chip + 1 : -1;
                return true;
            case Keys.Escape:
                SelectedChip = -1;
                return true;
            default:
                SelectedChip = -1;
                return false;
        }
    }

    internal override bool Take(int index)
    {
        Close();
        Picked = index;
        return Add(Suggestion(index));
    }

    internal override bool Accept()
    {
        Close();
        ReadOnlySpan<char> text = Editor.Text.Trim();
        if (text.IsEmpty)
        {
            return false;
        }

        int match = MatchIndex();
        if (match >= 0)
        {
            Picked = match;
            return Add(Suggestion(match));
        }

        if (MustMatch)
        {
            return false; // left in the text to correct
        }

        Picked = -1;
        return Add(StringOf(text));
    }

    private bool Add(string chip)
    {
        if (!AllowDuplicates && Has(chip, out string had))
        {
            Refused = had;
            Event = ComboEvent.ChipRefused;
            return true; // the app hears of it; the text stays to correct
        }

        Chips.Add(chip);
        Editor.SetText("");
        SelectedChip = -1;
        Event = ComboEvent.ChipAdded;
        return true;
    }

    // Whether there's a chip of this text, in either case, and its own text.
    private bool Has(string chip, out string had)
    {
        foreach (string each in Chips)
        {
            if (string.Equals(each, chip, StringComparison.OrdinalIgnoreCase))
            {
                had = each;
                return true;
            }
        }

        had = "";
        return false;
    }

    internal bool RemoveAt(int index)
    {
        if ((uint)index >= (uint)Chips.Count)
        {
            return false;
        }

        Removed = Chips[index];
        Chips.RemoveAt(index);
        Event = ComboEvent.ChipRemoved;
        SelectedChip = -1;
        return true;
    }
}
