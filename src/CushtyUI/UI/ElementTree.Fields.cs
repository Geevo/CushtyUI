using CushtyUI.Platform;

namespace CushtyUI;

// Fields: messages owed as the focus moves, a box round its text, and the presses and keys controls have first.
internal sealed partial class ElementTree<TMsg>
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
        // Read from the elements now, as a render may have changed their handlers since the focus moved.
        foreach (int listener in _focus.TakeChanged())
        {
            QueueMessage(_inputs[listener].FocusChange);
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

    // Who draws the focus ring for f: a number or password field's box rings round its text and buttons, and so does
    // a box the app marked RingsFocus round its text field.
    private int RingOwner(int field)
    {
        if (field < 0)
        {
            return field;
        }

        if (_fields.At(field) != null && _nodes[field].Parent >= 0 && _nodes[_nodes[field].Parent].RingsFocus)
        {
            return _nodes[field].Parent;
        }

        if (FrameOf(field) is >= 0 and int frame)
        {
            return frame;
        }

        // A row's cell that shows the ring for it.
        if (IsListRow(field) && RingCellOf(field) is >= 0 and int cell)
        {
            return cell;
        }

        return field;
    }

    // The box directly round a text field that is its MainPart (a number's with steppers, a search with its icon), or
    // -1: it takes the field's name, focus, ring and keys.
    private int FrameOf(int field) => _nodes[field].MainPart && _fields.At(field) != null ? _nodes[field].Parent : -1;

    // Whether a node is such a box.
    private bool FramesText(int node)
    {
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].MainPart && _fields.At(child) != null)
            {
                return true;
            }
        }

        return false;
    }

    // Presses --------------------------------------------------------------------------------------

    /// <summary>
    /// A press that a control takes before anything else (<see cref="ControlState.OnPress"/>: a number's stepper, which
    /// repeats while held, or a suggestion). Returns true if one took it.
    /// </summary>
    public bool FieldPointerDown(int hitVisualId, double now, int clicks = 1)
    {
        for (int current = _nodes.OfVisual(hitVisualId); current >= 0; current = _nodes[current].Parent)
        {
            ref Node node = ref _nodes[current];
            if (node.Disabled)
            {
                return false;
            }

            if (PressControlPart(current, clicks, now))
            {
                return true;
            }

            if (node.HasClick
                || node.Overlay
                || IsInputControl(current)
                || _fields.At(current) != null)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>The button was released: a control that took the press hears it.</summary>
    public void FieldPointerUp() => _controls.Release();

    // Keys ------------------------------------------------------------------------------------------

    /// <summary>
    /// Keys for controls (<see cref="ControlState.OnKey"/>), before a text field sees them. Returns true if the key was
    /// used.
    /// </summary>
    public bool FieldKey(int key, KeyModifiers modifiers, double now) => ControlKey(key, modifiers, now);

    /// <summary>The focused text field's <c>OnChange</c> message, after the user edited it.</summary>
    public bool TryFocusedChange(out TMsg message)
    {
        message = default;
        if (!_focus.IsLive || !_nodes[_focus.Node].HasChange)
        {
            return false;
        }

        message = _changes[_focus.Node];
        return true;
    }
}
