using GpuCs.Compositing;
using GpuCs.Platform;

namespace GpuCs.UI;

// Combo boxes and chip fields: the text keeps the focus while the keys move through the app's suggestions below it,
// take one, and (in a chip field) make, select and remove chips.
public sealed partial class ElementTree<TMsg>
{
    // The combo box or chip field whose text has the focus, or null.
    private ComboState? FocusedCombo =>
        _focused >= 0 && _nodes[_focused].Alive && _nodes[_focused].Part == ControlPart.FieldText
            ? _controls[_focused] as ComboState
            : null;

    // The text of a combo box or chip field was edited: its list opens and the app filters for the new text.
    private void ComboEdited()
    {
        if (FocusedCombo != null)
        {
            ComboEdited(_focused);
        }
    }

    private void ComboEdited(int text)
    {
        if (_controls[text] is not ComboState combo)
        {
            return;
        }

        combo.IsOpen = true;
        combo.Active = -1;
        combo.Event = ComboEvent.Edited;
        if (combo is ChipState chips)
        {
            chips.SelectedChip = -1;
        }

        _renderRequested = true;
        if (combo is PaletteCombo)
        {
            // The best match, which Enter takes, and the list back at its top to show it: scrolled down the last
            // matches, the one Enter takes was out of sight. The palette finds them itself.
            combo.Active = 0;
            int popup = ComboListOf(text);
            int rows = popup >= 0 ? _nodes[popup].FirstChild : -1;
            if (rows >= 0 && _nodes[rows].Layout.Scroll != ScrollMode.None)
            {
                _nodes[rows].ScrollY = 0;
                Send(CompositorCommand.ScrollTo(rows + 1, float.NaN, 0, ScrollToMode.Snap, _now));
            }

            return;
        }

        QueueMessage(_clicks[text]);
    }

    /// <summary>
    /// A screen reader set the text of the field <paramref name="visualId"/> (see <see cref="EditorOf"/>): a combo
    /// box or chip field hears of it and opens its list, as typing would.
    /// </summary>
    public void EditorTextSet(int visualId)
    {
        int node = NodeOf(visualId);
        if (node >= 0 && _nodes[node].Alive && _nodes[node].Part == ControlPart.FieldText)
        {
            ComboEdited(node);
        }
    }

    // Text typed or pasted into a chip field: each comma makes a chip of the text before it.
    private bool ChipText(ReadOnlySpan<char> typed)
    {
        if (typed.IndexOf(',') < 0 || FocusedCombo is not ChipState chips)
        {
            return false;
        }

        bool changed = false;
        while (true)
        {
            int comma = typed.IndexOf(',');
            if (comma < 0)
            {
                break;
            }

            if (comma > 0)
            {
                chips.Editor.Insert(typed[..comma]);
            }

            changed |= chips.Accept();
            if (!chips.Editor.Text.IsEmpty)
            {
                typed = default; // it must match and doesn't: left in the text to correct
                break;
            }

            typed = typed[(comma + 1)..].TrimStart();
        }

        if (changed)
        {
            QueueMessage(_clicks[_focused]);
        }

        if (!typed.IsEmpty)
        {
            chips.Editor.Insert(typed);
            ComboEdited();
        }

        _renderRequested = true;
        return true;
    }

    // The open list of the combo whose text is field, or -1: in its box, or (a palette's) beside it.
    private int ComboListOf(int field)
    {
        int box = _nodes[field].Parent;
        for (int depth = 0; depth < 2 && box >= 0; depth++, box = _nodes[box].Parent)
        {
            for (int child = _nodes[box].FirstChild; child >= 0; child = _nodes[child].NextSibling)
            {
                if (_nodes[child].Alive && _nodes[child].Part == ControlPart.ComboList)
                {
                    return child;
                }
            }
        }

        return -1;
    }

    // Moves the keyboard's suggestion and brings it into view (the list may not have realised it yet).
    private void SetActive(int field, ComboState combo, int active)
    {
        int lowest = combo is PaletteCombo && combo.Count > 0 ? 0 : -1; // a palette always has one to take
        active = Math.Clamp(active, lowest, combo.Count - 1);
        _renderRequested = true;
        if (active == combo.Active)
        {
            return;
        }

        combo.Active = active;
        int popup = ComboListOf(field);
        if (active < 0 || popup < 0)
        {
            return;
        }

        int rows = _nodes[popup].FirstChild;
        if (rows < 0)
        {
            return;
        }

        ref Node list = ref _nodes[rows];
        float stride = list.VRowHeight + list.Layout.Gap;
        var activeRow = new RectF(0, list.Layout.Padding.Top + (active * stride), list.Rect.Width, list.VRowHeight);
        Send(CompositorCommand.Reveal(rows + 1, activeRow, _now));
    }

    // Keys for a focused combo box or chip field, before the text sees them.
    private bool ComboKey(int field, ComboState combo, int key, KeyModifiers modifiers, out bool send, out TMsg message)
    {
        send = false;
        message = _clicks[field];
        bool alt = (modifiers & KeyModifiers.Alt) != 0;
        bool plain = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta | KeyModifiers.Shift)) == 0;
        bool open = combo.IsOpen && combo.Count > 0;
        var chips = combo as ChipState;
        if (chips != null && chips.SelectedChip >= 0 && ChipKey(chips, key, plain, ref send))
        {
            return true;
        }

        if (combo is PaletteCombo palette && PaletteKey(palette, key, plain, ref send, ref message))
        {
            return true;
        }

        if (combo is PaletteCombo && (alt || key is Keys.Escape or Keys.Tab))
        {
            return false; // Escape is the dialog's (its close message), and the list stays open
        }

        switch (key)
        {
            case Keys.Down or Keys.Up when alt:
                if (key == Keys.Up)
                {
                    combo.Close();
                }
                else
                {
                    combo.IsOpen = true;
                }

                _renderRequested = true;
                return true;
            case Keys.Down when plain:
                if (!open)
                {
                    combo.IsOpen = true;
                    SetActive(field, combo, 0);
                    return true;
                }

                SetActive(field, combo, combo.Active + 1);
                return true;
            case Keys.Up when plain && open:
                SetActive(field, combo, combo.Active - 1);
                return true;
            case Keys.PageDown when plain && open:
                SetActive(field, combo, Math.Max(combo.Active, 0) + Ui<TMsg>.ComboVisibleRows);
                return true;
            case Keys.PageUp when plain && open:
                SetActive(field, combo, Math.Max(combo.Active - Ui<TMsg>.ComboVisibleRows, 0));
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
                if (send || wasOpen || (chips != null && !combo.Editor.Text.IsEmpty))
                {
                    return true;
                }

                return false; // nothing to accept: Enter goes on (a dialog's default button)
            case Keys.Escape when modifiers == KeyModifiers.None:
                if (combo.IsOpen)
                {
                    combo.Close();
                    _renderRequested = true;
                    return true;
                }

                if (combo.Editor.Text.IsEmpty)
                {
                    return false; // leaves the field
                }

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
            case Keys.Left when plain
                && chips != null
                && chips.Chips.Count > 0
                && combo.Editor.Caret == 0
                && !combo.Editor.HasSelection:
                chips.SelectedChip = chips.Chips.Count - 1;
                combo.Close();
                _renderRequested = true;
                return true;
        }

        return false;
    }

    // Enter on a palette takes the active command, which closes it; with none matching, Enter does nothing.
    private bool PaletteKey(PaletteCombo palette, int key, bool plain, ref bool send, ref TMsg message)
    {
        if (key is not (Keys.Enter or Keys.KeypadEnter) || !plain)
        {
            return false;
        }

        _renderRequested = true;
        send = TakeCommand(palette, palette.Active, ref message);
        return true;
    }

    // The command at index of the palette's matches: its message, and the palette closed and told of it.
    private static bool TakeCommand(PaletteCombo palette, int index, ref TMsg message)
    {
        PaletteState state = palette.Palette;
        if (state.Commands is not IReadOnlyList<PaletteCommand<TMsg>> commands || (uint)index >= (uint)state.ShownCount)
        {
            return false;
        }

        int command = state.Shown[index];
        if ((uint)command >= (uint)commands.Count)
        {
            return false;
        }

        message = commands[command].Run;
        state.Taken(commands[command].Name, commands[command].Group);
        return true;
    }

    // Keys while a chip is selected: Backspace and Delete remove it, Left and Right move, anything else goes back to
    // the text.
    private bool ChipKey(ChipState chips, int key, bool plain, ref bool send)
    {
        int chip = chips.SelectedChip;
        _renderRequested = true;
        switch (key)
        {
            case Keys.Backspace or Keys.Delete when plain:
                send = chips.RemoveAt(chip);
                if (key == Keys.Backspace && chip > 0)
                {
                    chips.SelectedChip = chip - 1; // Backspace walks back through them
                }

                return true;
            case Keys.Left when plain:
                chips.SelectedChip = Math.Max(0, chip - 1);
                return true;
            case Keys.Right when plain:
                chips.SelectedChip = chip + 1 < chips.Chips.Count ? chip + 1 : -1;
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
    private bool ComboPointerDown(int node, out bool send, out TMsg message)
    {
        send = false;
        message = _clicks[node];
        if (_controls[node] is not ComboState combo)
        {
            return false;
        }

        if (_nodes[node].Part == ControlPart.ComboOption && combo is PaletteCombo palette)
        {
            send = TakeCommand(palette, _nodes[node].OptionIndex, ref message);
        }
        else if (_nodes[node].Part == ControlPart.ComboOption)
        {
            int text = ComboTextOf(node);
            if (text >= 0)
            {
                SetFocus(text);
            }

            send = combo.Take(_nodes[node].OptionIndex);
        }
        else if (_nodes[node].Part == ControlPart.ChipRemove && combo is ChipState chips)
        {
            int chip = _nodes[node].Parent;
            int text = ComboTextOf(node);
            if (text >= 0 && _focused != text)
            {
                SetFocus(text);
            }

            send = chip >= 0 && chips.RemoveAt(_nodes[chip].OptionIndex);
        }
        else
        {
            return false;
        }

        _renderRequested = true;
        return true;
    }

    // The text of the combo box or chip field n is in.
    private int ComboTextOf(int node)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].Part is ControlPart.Combo or ControlPart.ChipField)
            {
                return FieldTextIn(node);
            }
        }

        return -1;
    }

    // A press outside a combo's open list (and its text) closes it; the press goes on.
    private void CloseComboOutside(int hitVisualId)
    {
        if (FocusedCombo is not { IsOpen: true } combo || combo is PaletteCombo)
        {
            return; // a palette's list is open while it is; a press outside it is the dialog's
        }

        int box = _nodes[_focused].Parent;
        if (box >= 0 && IsInside(NodeOf(hitVisualId), box))
        {
            return;
        }

        combo.Close();
        _renderRequested = true;
    }

    // A screen reader's click on a suggestion or a chip's remove button.
    private bool IsComboClick(int node) =>
        _nodes[node].Part is ControlPart.ComboOption or ControlPart.ChipRemove && _controls[node] is ComboState;
}
