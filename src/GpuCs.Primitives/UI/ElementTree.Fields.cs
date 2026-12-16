using GpuCs.Platform;

namespace GpuCs.UI;

// Fields: messages owed as the focus moves, a box round its text, and the presses and keys controls have first.
public sealed partial class ElementTree<TMsg>
{
    // Messages the tree owes the app from places that return none (focus leaving a field commits it).
    private TMsg[] _fieldMessages = new TMsg[4];
    private int _fieldMessageCount;

    private void QueueMessage(TMsg message)
    {
        if (_fieldMessageCount == _fieldMessages.Length)
        {
            Array.Resize(ref _fieldMessages, _fieldMessageCount * 2);
        }

        _fieldMessages[_fieldMessageCount++] = message;
    }

    /// <summary>
    /// A message the tree owes the app (a number or hex field read back as focus left it), oldest first. The host
    /// drains these after each event.
    /// </summary>
    public bool TryTakeMessage(out TMsg message)
    {
        if (_focused != _focusSeen)
        {
            NoteFocusChange();
        }

        if (_fieldMessageCount == 0)
        {
            message = default;
            return false;
        }

        message = _fieldMessages[0];
        _fieldMessageCount--;
        Array.Copy(_fieldMessages, 1, _fieldMessages, 0, _fieldMessageCount);
        _fieldMessages[_fieldMessageCount] = default;
        return true;
    }

    private int _focusSeen = -1; // the focus as the app last heard of it
    private int[] _focusHolders = new int[4]; // the elements with OnFocusChange round it then
    private int _focusHolderCount;

    // The focus moved since the app last heard: each OnFocusChange element round only one of where it was and where it
    // is hears so, those it left first. Read from the elements now, as a render may have changed their handlers.
    private void NoteFocusChange()
    {
        int seen = _focusHolderCount;
        int focused = _focused >= 0 && _nodes[_focused].Alive ? _focused : -1;
        _focusSeen = _focused;
        int now = 0;
        for (int node = focused; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].HasInput && _inputs[node].HasFocusChange)
            {
                now++;
            }
        }

        if (seen == 0 && now == 0)
        {
            return;
        }

        if (_focusHolders.Length < seen + now)
        {
            Array.Resize(ref _focusHolders, (seen + now) * 2);
        }

        // Where it is goes after where it was, in the same array.
        int count = seen;
        for (int node = focused; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].HasInput && _inputs[node].HasFocusChange)
            {
                _focusHolders[count++] = node;
            }
        }

        for (int i = 0; i < seen; i++)
        {
            int left = _focusHolders[i];
            if (_nodes[left].Alive
                && _nodes[left].HasInput
                && _inputs[left].HasFocusChange
                && Array.IndexOf(_focusHolders, left, seen, now) < 0)
            {
                QueueMessage(_inputs[left].FocusChange);
            }
        }

        for (int i = seen; i < count; i++)
        {
            if (Array.IndexOf(_focusHolders, _focusHolders[i], 0, seen) < 0)
            {
                QueueMessage(_inputs[_focusHolders[i]].FocusChange);
            }
        }

        Array.Copy(_focusHolders, seen, _focusHolders, 0, now);
        _focusHolderCount = now;
    }

    // Focus left a field that reads its text back (a combo box).
    private void FieldBlurred(int old)
    {
        if (_nodes[old].Part != ControlPart.FieldText || _controls[old] is not ICommitField field)
        {
            return;
        }

        if (field.Commit())
        {
            QueueMessage(_clicks[old]);
        }

        _renderRequested = true;
    }

    // Who draws the focus ring for f: a number or password field's box rings round its text and buttons, and so does
    // a box the app marked RingsFocus round its text field.
    private int RingOwner(int field)
    {
        if (field < 0)
        {
            return field;
        }

        if (_editors[field] != null && _nodes[field].Parent >= 0 && _nodes[_nodes[field].Parent].RingsFocus)
        {
            return _nodes[field].Parent;
        }

        if (FrameOf(field) is >= 0 and int frame)
        {
            return frame;
        }

        if (_nodes[field].Part == ControlPart.TableRow && _controls[field] is TableState { CellSelection: true })
        {
            int cell = ActiveCellOf(field);
            return cell >= 0 ? cell : field;
        }

        if (_nodes[field].Part != ControlPart.FieldText)
        {
            return field;
        }

        int box = _nodes[field].Parent;
        return box >= 0 && _nodes[box].Part is ControlPart.Combo or ControlPart.ChipField ? box : field;
    }

    // The box directly round a text field that is its MainPart (a number's with steppers, a search with its icon), or
    // -1: it takes the field's name, focus, ring and keys.
    private int FrameOf(int field) => _nodes[field].MainPart && _editors[field] != null ? _nodes[field].Parent : -1;

    // Whether a node is such a box.
    private bool FramesText(int node)
    {
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].MainPart && _editors[child] != null)
            {
                return true;
            }
        }

        return false;
    }

    // The field's text inside its box.
    private int FieldTextIn(int box)
    {
        for (int child = _nodes[box].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Alive && _nodes[child].Part == ControlPart.FieldText)
            {
                return child;
            }
        }

        return -1;
    }

    // Presses --------------------------------------------------------------------------------------

    /// <summary>
    /// A press that a control takes before anything else (<see cref="ControlState.OnPress"/>: a number's stepper, which
    /// repeats while held), or a combo box's option. Returns true if one took it; <paramref name="send"/> and its
    /// message if the value changed.
    /// </summary>
    public bool FieldPointerDown(int hitVisualId, double now, out bool send, out TMsg message)
    {
        send = false;
        message = default;
        for (int current = NodeOf(hitVisualId); current >= 0; current = _nodes[current].Parent)
        {
            ref Node node = ref _nodes[current];
            if (node.Disabled)
            {
                return false;
            }

            if (PressControlPart(current, now))
            {
                return true;
            }

            if (node.Part is ControlPart.ComboOption or ControlPart.ChipRemove)
            {
                _now = now;
                LastCommands = 0;
                if (ComboPointerDown(current, out send, out message))
                {
                    return true;
                }
            }

            if (node.HasClick
                || node.Overlay
                || IsInputControl(current)
                || _editors[current] != null
                || IsHandle(current))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>The button was released: a control that took the press hears it.</summary>
    public void FieldPointerUp() => ReleaseHeldPart();

    // Keys ------------------------------------------------------------------------------------------

    /// <summary>
    /// Keys for controls (<see cref="ControlState.OnKey"/>) and combo boxes, before a text field sees them. Returns
    /// true if the key was used; <paramref name="send"/> and the field's message if the value changed.
    /// </summary>
    public bool FieldKey(int key, KeyModifiers modifiers, double now, out bool send, out TMsg message)
    {
        send = false;
        message = default;
        if (ControlKey(key, modifiers, now))
        {
            return true;
        }

        if (_focused < 0 || !_nodes[_focused].Alive || _nodes[_focused].Disabled)
        {
            return false;
        }

        int focused = _focused;
        if (FocusedCombo is { } combo)
        {
            _now = now;
            if (ComboKey(focused, combo, key, modifiers, out send, out message))
            {
                LastCommands = 0;
                return true;
            }

            send = false;
            message = default;
        }

        return false;
    }
}
