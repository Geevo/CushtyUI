using GpuCs.Compositing;
using GpuCs.Platform;

namespace GpuCs.UI;

// Combo boxes and chip fields: the text keeps the focus while the keys move through the app's suggestions below it,
// take one, and (in a chip field) make, select and remove chips.
public sealed partial class ElementTree<TMsg>
{
    // The combo box or chip field whose text has the focus, or null.
    private ComboState? FocusedCombo =>
        _focused >= 0 && _nodes[_focused].Alive && _nodes[_focused].Part == ControlPart.FieldText ? _controls[_focused] as ComboState : null;

    // The text of a combo box or chip field was edited: its list opens and the app filters for the new text.
    private void ComboEdited()
    {
        if (FocusedCombo != null) ComboEdited(_focused);
    }

    private void ComboEdited(int text)
    {
        if (_controls[text] is not ComboState combo) return;
        combo.IsOpen = true;
        combo.Active = -1;
        combo.Event = ComboEvent.Edited;
        if (combo is ChipState chips) chips.SelectedChip = -1;
        QueueMessage(_clicks[text]);
        _renderRequested = true;
    }

    /// <summary>
    /// A screen reader set the text of the field <paramref name="visualId"/> (see <see cref="EditorOf"/>): a combo
    /// box or chip field hears of it and opens its list, as typing would.
    /// </summary>
    public void EditorTextSet(int visualId)
    {
        int n = NodeOf(visualId);
        if (n >= 0 && _nodes[n].Alive && _nodes[n].Part == ControlPart.FieldText) ComboEdited(n);
    }

    // Text typed or pasted into a chip field: each comma makes a chip of the text before it.
    private bool ChipText(ReadOnlySpan<char> typed)
    {
        if (typed.IndexOf(',') < 0 || FocusedCombo is not ChipState chips) return false;
        bool changed = false;
        while (true)
        {
            int comma = typed.IndexOf(',');
            if (comma < 0) break;
            if (comma > 0) chips.Editor.Insert(typed[..comma]);
            changed |= chips.Accept();
            if (!chips.Editor.Text.IsEmpty)
            {
                typed = default; // it must match and doesn't: left in the text to correct
                break;
            }
            typed = typed[(comma + 1)..].TrimStart();
        }
        if (changed) QueueMessage(_clicks[_focused]);
        if (!typed.IsEmpty)
        {
            chips.Editor.Insert(typed);
            ComboEdited();
        }
        _renderRequested = true;
        return true;
    }

    // The open list of the combo whose text is f, or -1.
    private int ComboListOf(int f)
    {
        int box = _nodes[f].Parent;
        if (box < 0) return -1;
        for (int c = _nodes[box].FirstChild; c >= 0; c = _nodes[c].NextSibling)
            if (_nodes[c].Alive && _nodes[c].Part == ControlPart.ComboList) return c;
        return -1;
    }

    // Moves the keyboard's suggestion and brings it into view (the list may not have realised it yet).
    private void SetActive(int f, ComboState combo, int active)
    {
        active = Math.Clamp(active, -1, combo.Count - 1);
        _renderRequested = true;
        if (active == combo.Active) return;
        combo.Active = active;
        int popup = ComboListOf(f);
        if (active < 0 || popup < 0) return;
        int rows = _nodes[popup].FirstChild;
        if (rows < 0) return;
        ref Node l = ref _nodes[rows];
        float stride = l.VRowHeight + l.Layout.Gap;
        Send(CompositorCommand.Reveal(rows + 1, new RectF(0, l.Layout.Padding.Top + active * stride, l.Rect.Width, l.VRowHeight), _now));
    }

    // Keys for a focused combo box or chip field, before the text sees them.
    private bool ComboKey(int f, ComboState combo, int key, KeyModifiers modifiers, out bool send, out TMsg message)
    {
        send = false;
        message = _clicks[f];
        bool alt = (modifiers & KeyModifiers.Alt) != 0;
        bool plain = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta | KeyModifiers.Shift)) == 0;
        bool open = combo.IsOpen && combo.Count > 0;
        ChipState? chips = combo as ChipState;
        if (chips != null && chips.SelectedChip >= 0 && ChipKey(chips, key, plain, ref send)) return true;
        switch (key)
        {
            case Keys.Down or Keys.Up when alt:
                if (key == Keys.Up) combo.Close();
                else combo.IsOpen = true;
                _renderRequested = true;
                return true;
            case Keys.Down when plain:
                if (!open)
                {
                    combo.IsOpen = true;
                    SetActive(f, combo, 0);
                    return true;
                }
                SetActive(f, combo, combo.Active + 1);
                return true;
            case Keys.Up when plain && open:
                SetActive(f, combo, combo.Active - 1);
                return true;
            case Keys.PageDown when plain && open:
                SetActive(f, combo, Math.Max(combo.Active, 0) + Ui<TMsg>.ComboVisibleRows);
                return true;
            case Keys.PageUp when plain && open:
                SetActive(f, combo, Math.Max(combo.Active - Ui<TMsg>.ComboVisibleRows, 0));
                return true;
            case Keys.Enter or Keys.KeypadEnter when plain:
                _renderRequested = true;
                if (open && combo.Active >= 0)
                {
                    send = combo.Take(combo.Active);
                    return true;
                }
                bool wasOpen = combo.IsOpen;
                send = combo.Accept();
                if (send || wasOpen || (chips != null && !combo.Editor.Text.IsEmpty)) return true;
                return false; // nothing to accept: Enter goes on (a dialog's default button)
            case Keys.Escape when modifiers == KeyModifiers.None:
                if (combo.IsOpen)
                {
                    combo.Close();
                    _renderRequested = true;
                    return true;
                }
                if (combo.Editor.Text.IsEmpty) return false; // leaves the field
                combo.Editor.SetText("");
                combo.Event = ComboEvent.Edited;
                send = true;
                _renderRequested = true;
                return true;
            case Keys.Tab:
                if (combo.IsOpen)
                {
                    combo.Close();
                    _renderRequested = true;
                }
                return false;
            case Keys.Backspace when plain && chips != null && chips.Chips.Count > 0 && combo.Editor.Text.IsEmpty:
            case Keys.Left when plain && chips != null && chips.Chips.Count > 0 && combo.Editor.Caret == 0 && !combo.Editor.HasSelection:
                chips.SelectedChip = chips.Chips.Count - 1;
                combo.Close();
                _renderRequested = true;
                return true;
        }
        return false;
    }

    // Keys while a chip is selected: Backspace and Delete remove it, Left and Right move, anything else goes back to
    // the text.
    private bool ChipKey(ChipState chips, int key, bool plain, ref bool send)
    {
        int i = chips.SelectedChip;
        _renderRequested = true;
        switch (key)
        {
            case Keys.Backspace or Keys.Delete when plain:
                send = chips.RemoveAt(i);
                if (key == Keys.Backspace && i > 0) chips.SelectedChip = i - 1; // Backspace walks back through them
                return true;
            case Keys.Left when plain:
                chips.SelectedChip = Math.Max(0, i - 1);
                return true;
            case Keys.Right when plain:
                chips.SelectedChip = i + 1 < chips.Chips.Count ? i + 1 : -1;
                return true;
            case Keys.Escape:
                chips.SelectedChip = -1;
                return true;
            default:
                chips.SelectedChip = -1;
                return false;
        }
    }

    // A press on a suggestion takes it, and on a chip's remove button removes the chip; the text keeps the focus.
    private bool ComboPointerDown(int n, out bool send, out TMsg message)
    {
        send = false;
        message = _clicks[n];
        if (_controls[n] is not ComboState combo) return false;
        if (_nodes[n].Part == ControlPart.ComboOption)
        {
            int text = ComboTextOf(n);
            if (text >= 0) SetFocus(text);
            send = combo.Take(_nodes[n].OptionIndex);
        }
        else if (_nodes[n].Part == ControlPart.ChipRemove && combo is ChipState chips)
        {
            int chip = _nodes[n].Parent, text = ComboTextOf(n);
            if (text >= 0 && _focused != text) SetFocus(text);
            send = chip >= 0 && chips.RemoveAt(_nodes[chip].OptionIndex);
        }
        else return false;
        _renderRequested = true;
        return true;
    }

    // The text of the combo box or chip field n is in.
    private int ComboTextOf(int n)
    {
        for (; n >= 0; n = _nodes[n].Parent)
            if (_nodes[n].Part is ControlPart.Combo or ControlPart.ChipField) return FieldTextIn(n);
        return -1;
    }

    // A press outside a combo's open list (and its text) closes it; the press goes on.
    private void CloseComboOutside(int hitVisualId)
    {
        if (FocusedCombo is not { IsOpen: true } combo) return;
        int box = _nodes[_focused].Parent;
        if (box >= 0 && IsInside(NodeOf(hitVisualId), box)) return;
        combo.Close();
        _renderRequested = true;
    }

    // A screen reader's click on a suggestion or a chip's remove button.
    private bool IsComboClick(int n) => _nodes[n].Part is ControlPart.ComboOption or ControlPart.ChipRemove && _controls[n] is ComboState;
}
