namespace GpuCs.UI;

// Toasts: the stack's timers (paused while the pointer or the focus is in it), its buttons, and F6 into it and back.
public sealed partial class ElementTree<TMsg>
{
    private const float ToastMargin = 6; // and the slots' room for their shadows: the cards end 16 px from the edges
    private int _toastStack = -1;  // the Toasts() overlay found by the last update, or -1
    private int _toastReturn = -1; // where F6 came from

    private ToastState? Toasts => _toastStack >= 0 && _nodes[_toastStack].Alive ? _controls[_toastStack] as ToastState : null;

    /// <summary>When a toast times out or a leaving one is removed, or +inf.</summary>
    public double ToastTimerDue => Toasts?.NextDue() ?? double.PositiveInfinity;

    /// <summary>Times toasts out and removes those done leaving; a timeout is a message the host takes.</summary>
    public void ToastTimer(double now)
    {
        if (Toasts is not { } state) return;
        _now = now;
        if (state.Expire(now, out bool changed)) QueueMessage(_clicks[_toastStack]);
        if (changed) _renderRequested = true;
    }

    // After an update, the pointer or the focus moving: start, pause or resume the timers.
    private void SyncToasts()
    {
        if (Toasts is not { } state) return;
        bool paused = (_hovered >= 0 && IsInside(_hovered, _toastStack)) || (_focused >= 0 && IsInside(_focused, _toastStack));
        if (state.Sync(_now, paused)) _renderRequested = true; // a toast came in: describe it again at rest, and it springs there
    }

    // A toast's action or close button: the toast leaves and the app hears which.
    private void PrepareToastClick(int n)
    {
        if (_nodes[n].Part is not (ControlPart.ToastAction or ControlPart.ToastClose) || _controls[n] is not ToastState state) return;
        state.Pressed(_nodes[n].OptionIndex, _nodes[n].Part == ControlPart.ToastAction, _now);
    }

    /// <summary>
    /// F6: the focus goes to the newest toast's first button, or, from inside the stack, back where it was.
    /// False when there is no toast to go to.
    /// </summary>
    public bool ToastKey(double now)
    {
        if (Toasts is null) return false;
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
        for (int t = _nodes[_toastStack].FirstChild; t >= 0; t = _nodes[t].NextSibling)
        {
            int end = NextOutside(t);
            for (int n = t; n >= 0 && n != end; n = NextPreOrder(n))
                if (IsFocusable(n))
                {
                    target = n;
                    break;
                }
        }
        if (target < 0) return false;
        _toastReturn = _focused;
        SetFocus(target);
        return true;
    }
}
