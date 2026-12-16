using GpuCs.Platform;

namespace GpuCs.UI;

// The app's own controls (ControlState): their timers, the pointer or the focus coming into them, the clicks on their
// parts, their keys. And the keys that move the focus into an area and back (FocusKey).
public sealed partial class ElementTree<TMsg> : IControlHost
{
    private readonly List<int> _ownControls = []; // the elements with a ControlState, as of the last render
    private readonly List<int> _focusAreas = [];  // the elements with a FocusKey, as of the last render
    private int _focusCameFrom = -1;              // where the focus was before a FocusKey moved it
    private int _heldPart = -1;                   // the part a control's OnPress took, until it is released
    private int _heldControl = -1;

    double IControlHost.Now => _now;

    /// <summary>When the first control's timer is due, or +inf.</summary>
    public double ControlTimerDue
    {
        get
        {
            double due = double.PositiveInfinity;
            foreach (int node in _ownControls)
            {
                if (ControlAt(node) is { } control)
                {
                    due = Math.Min(due, control.Due);
                }
            }

            return due;
        }
    }

    private ControlState? ControlAt(int node) =>
        _nodes[node].Alive && _nodes[node].HasInput ? _inputs[node].Control : null;

    /// <summary>Runs the hook of each control whose timer is due; what one sends is a message the host takes.</summary>
    public void ControlTimer(double now)
    {
        _now = now;
        foreach (int node in _ownControls)
        {
            if (ControlAt(node) is not { } control || control.Due > now)
            {
                continue;
            }

            if (node == _heldControl && !StillHeld())
            {
                ReleaseHeldPart();
            }

            if (control.Due <= now)
            {
                LastCommands = 0;
                control.FireTimer(this, node);
            }
        }
    }

    void IControlHost.AfterHook(int node, bool send, bool redraw)
    {
        if (send)
        {
            QueueMessage(_inputs[node].ControlMessage);
        }

        _renderRequested |= redraw;
    }

    // After an update.
    private void ControlsRendered()
    {
        foreach (int node in _ownControls)
        {
            if (ControlAt(node) is { } control)
            {
                control.FireRendered(this, node, InsideControl(node), FocusInside(node));
            }
        }
    }

    // After the pointer or the focus moved.
    private void SyncInsideControls()
    {
        foreach (int node in _ownControls)
        {
            if (ControlAt(node) is { } control)
            {
                control.FireInside(this, node, InsideControl(node));
            }
        }
    }

    // As the focus moves.
    private void SyncFocusedControls()
    {
        foreach (int node in _ownControls)
        {
            if (ControlAt(node) is { } control)
            {
                control.FireFocus(this, node, FocusInside(node));
            }
        }
    }

    private bool InsideControl(int node) => (_hovered >= 0 && IsInside(_hovered, node)) || FocusInside(node);

    private bool FocusInside(int node) => _focused >= 0 && IsInside(_focused, node);

    void IControlHost.FocusMainPart(int node) => SetFocus(InnerPart(node));

    // The nearest control round a node, itself included, or -1.
    private int ControlAround(int node)
    {
        while (node >= 0 && ControlAt(node) is null)
        {
            node = _nodes[node].Parent;
        }

        return node;
    }

    // A key goes to the controls round the focus before what has it, the nearest first, until one uses it.
    private bool ControlKey(int key, KeyModifiers modifiers, double now)
    {
        if (_focused < 0 || !_nodes[_focused].Alive || _nodes[_focused].Disabled)
        {
            return false;
        }

        for (int node = ControlAround(_focused); node >= 0; node = ControlAround(_nodes[node].Parent))
        {
            _now = now;
            if (ControlAt(node)!.FireKey(this, node, key, modifiers))
            {
                LastCommands = 0;
                return true;
            }
        }

        return false;
    }

    // A press on a control's part, which the control may take.
    private bool PressControlPart(int node, double now)
    {
        int around = _nodes[node].HasInput ? ControlAround(node) : -1;
        if (around < 0 || _inputs[node].ClickPart is not { } part)
        {
            return false;
        }

        _now = now;
        LastCommands = 0;
        if (!ControlAt(around)!.FirePress(this, around, part))
        {
            return false;
        }

        _heldPart = node;
        _heldControl = around;
        _pressed = node;
        SyncPaint(node, interaction: true);
        return true;
    }

    // The part is still there, pressed and usable, with no dialog opened over it.
    private bool StillHeld()
    {
        int modal = TopModal();
        return _nodes[_heldPart].Alive
            && _pressed == _heldPart
            && !_nodes[_heldPart].Disabled
            && (modal < 0 || IsInside(_heldPart, modal));
    }

    private void ReleaseHeldPart()
    {
        int around = _heldControl;
        _heldPart = -1;
        _heldControl = -1;
        if (around >= 0)
        {
            ControlAt(around)?.FireRelease(this, around);
        }
    }

    private bool SetControlValue(int node, double value)
    {
        int around = ControlAround(node);
        return around >= 0
            && _nodes[node].HasInput
            && _inputs[node].HasValue
            && ControlAt(around)!.FireSetValue(this, around, value);
    }

    // A click on a control's part: the control round it hears which, before the click's own message.
    private void ClickControlPart(int node)
    {
        if (!_nodes[node].HasInput || _inputs[node].ClickPart is not { } part)
        {
            return;
        }

        int around = ControlAround(node);
        if (around >= 0)
        {
            ControlAt(around)!.FireClick(this, around, part);
        }
    }

    /// <summary>
    /// A key an element was given with <c>FocusKey</c>: the focus goes into that element, on from one area to the next
    /// with the same key, and from the last back where it was. False when no area with the key has anything to focus,
    /// or a dialog is open over them: the focus stays in the dialog.
    /// </summary>
    public bool MoveFocusByKey(int key, KeyModifiers modifiers, double now)
    {
        if (_focusAreas.Count == 0)
        {
            return false;
        }

        var chord = new KeyChord(key, modifiers);
        int modal = TopModal();
        int current = -1;
        for (int i = 0; i < _focusAreas.Count; i++)
        {
            if (TakesKey(_focusAreas[i], chord, modal) && _focused >= 0 && IsInside(_focused, _focusAreas[i]))
            {
                current = i;
            }
        }

        for (int i = current + 1; i < _focusAreas.Count; i++)
        {
            int target = TakesKey(_focusAreas[i], chord, modal) ? FocusTargetIn(_focusAreas[i]) : -1;
            if (target < 0)
            {
                continue;
            }

            if (current < 0)
            {
                _focusCameFrom = _focused;
            }

            MoveFocusTo(target, now);
            return true;
        }

        if (current < 0)
        {
            return false;
        }

        int back = _focusCameFrom;
        _focusCameFrom = -1;
        MoveFocusTo(back >= 0 && _nodes[back].Alive && IsFocusable(back) ? back : -1, now);
        return true;
    }

    private void MoveFocusTo(int node, double now)
    {
        _now = now;
        LastCommands = 0;
        SetFocus(node);
    }

    private bool TakesKey(int area, KeyChord chord, int modal) =>
        _nodes[area].Alive
            && _nodes[area].HasInput
            && _inputs[area].FocusKey == chord
            && (modal < 0 || IsInside(area, modal));

    // The first thing in the area that takes the focus, or the first in the last of its children that has one.
    private int FocusTargetIn(int area)
    {
        int target = -1;
        for (int child = _nodes[area].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            int end = NextOutside(child);
            for (int node = child; node >= 0 && node != end; node = NextPreOrder(node))
            {
                if (IsFocusable(node))
                {
                    target = node;
                    break;
                }
            }

            if (target >= 0 && !_inputs[area].FocusesLast)
            {
                break;
            }
        }

        return target;
    }
}
