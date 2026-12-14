namespace GpuCs.UI;

// Toasts: the stack's timers (paused while the pointer or the focus is in it), its buttons, and F6 into it and back.
public sealed partial class ElementTree<TMsg>
{
    private const float ToastMargin = 6; // and the slots' room for their shadows: the cards end 16 px from the edges
    private const float ToastTopRoom = 8; // a slot's top is 2 px, not its shadows' 10, so a top stack's moves down 8
    private int _toastStack = -1;  // the Toasts() overlay found by the last update, or -1
    private int _toastReturn = -1; // where F6 came from

    private ToastState? Toasts =>
        _toastStack >= 0 && _nodes[_toastStack].Alive ? _controls[_toastStack] as ToastState : null;

    /// <summary>When a toast times out or a leaving one is removed, or +inf.</summary>
    public double ToastTimerDue => Toasts?.NextDue() ?? double.PositiveInfinity;

    /// <summary>Times toasts out and removes those done leaving; a timeout is a message the host takes.</summary>
    public void ToastTimer(double now)
    {
        if (Toasts is not { } state)
        {
            return;
        }

        _now = now;
        if (state.Expire(now, out bool changed))
        {
            QueueMessage(_clicks[_toastStack]);
        }

        if (changed)
        {
            _renderRequested = true;
        }
    }

    // After an update, the pointer or the focus moving: start, pause or resume the timers.
    private void SyncToasts()
    {
        if (Toasts is not { } state)
        {
            return;
        }

        bool paused = (_hovered >= 0 && IsInside(_hovered, _toastStack))
            || (_focused >= 0 && IsInside(_focused, _toastStack));
        if (state.Sync(_now, paused))
        {
            _renderRequested = true; // a toast came in: describe it again at rest, and it springs there
        }
    }

    // A toast's action or close button: the toast leaves and the app hears which.
    private void PrepareToastClick(int node)
    {
        if (_nodes[node].Part is not (ControlPart.ToastAction or ControlPart.ToastClose)
            || _controls[node] is not ToastState state)
        {
            return;
        }

        state.Pressed(_nodes[node].OptionIndex, _nodes[node].Part == ControlPart.ToastAction, _now);
    }

    /// <summary>
    /// F6: the focus goes to the newest toast's first button, or, from inside the stack, back where it was.
    /// False when there is no toast to go to, or a dialog is open over the stack: the focus stays in the dialog.
    /// </summary>
    public bool ToastKey(double now)
    {
        if (Toasts is null)
        {
            return false;
        }

        int modal = TopModal();
        if (modal >= 0 && !IsInside(_toastStack, modal))
        {
            return false;
        }

        _now = now;
        LastCommands = 0;
        if (_focused >= 0 && IsInside(_focused, _toastStack))
        {
            int back = _toastReturn >= 0 && _nodes[_toastReturn].Alive && IsFocusable(_toastReturn) ? _toastReturn : -1;
            _toastReturn = -1;
            SetFocus(back);
            return true;
        }
        // The newest toast that isn't leaving: the last child that takes the focus.
        int target = -1;
        for (int toast = _nodes[_toastStack].FirstChild; toast >= 0; toast = _nodes[toast].NextSibling)
        {
            int end = NextOutside(toast);
            for (int node = toast; node >= 0 && node != end; node = NextPreOrder(node))
            {
                if (IsFocusable(node))
                {
                    target = node;
                    break;
                }
            }
        }

        if (target < 0)
        {
            return false;
        }

        _toastReturn = _focused;
        SetFocus(target);
        return true;
    }
}
