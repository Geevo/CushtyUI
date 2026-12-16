namespace GpuCs.UI;

/// <summary>
/// What a control of the app's own keeps from render to render, with the moments it can act on: keep one per control
/// and give it to its element with <c>Control(state, message)</c> every render. A stack of notices that times them out
/// while nobody is reading one is such a control: it sets <see cref="Due"/>, and holds it while
/// <see cref="Inside"/>. The hooks run on the app's thread, between renders, and allocate nothing.
/// </summary>
public abstract class ControlState
{
    private bool _sent;
    private bool _redraw;

    /// <summary>When <see cref="OnTimer"/> runs, on the window's clock; infinity, as at first, for never.</summary>
    public double Due { get; protected set; } = double.PositiveInfinity;

    /// <summary>The window's clock as the hook runs, in seconds.</summary>
    protected double Now { get; private set; }

    /// <summary>The pointer is over the control's element or something in it, or the focus is in it.</summary>
    protected bool Inside { get; private set; }

    /// <summary>
    /// The window was rendered with the control in it: what the app changed meanwhile is known now.
    /// </summary>
    protected virtual void OnRendered()
    {
    }

    /// <summary><see cref="Inside"/> changed.</summary>
    protected virtual void OnInside()
    {
    }

    /// <summary>The clock reached <see cref="Due"/>. It runs again while that stays in the past.</summary>
    protected virtual void OnTimer()
    {
    }

    /// <summary>
    /// The element in it made with <c>ClickPart(part)</c> was clicked, pressed with a key or by a screen reader. That
    /// element's own <c>OnClick</c> message comes after.
    /// </summary>
    protected virtual void OnClick(int part)
    {
    }

    /// <summary>From a hook: sends the control's message.</summary>
    protected void Send() => _sent = true;

    /// <summary>From a hook: describes the window again without a message.</summary>
    protected void Redraw() => _redraw = true;

    internal void FireRendered(double now, bool inside, out bool send, out bool redraw)
    {
        Begin(now);
        Inside = inside;
        OnRendered();
        End(out send, out redraw);
    }

    internal void FireInside(double now, bool inside, out bool send, out bool redraw)
    {
        Begin(now);
        if (inside != Inside)
        {
            Inside = inside;
            OnInside();
        }

        End(out send, out redraw);
    }

    internal void FireTimer(double now, out bool send, out bool redraw)
    {
        Begin(now);
        OnTimer();
        End(out send, out redraw);
    }

    internal void FireClick(double now, int part, out bool send, out bool redraw)
    {
        Begin(now);
        OnClick(part);
        End(out send, out redraw);
    }

    private void Begin(double now)
    {
        Now = now;
        _sent = _redraw = false;
    }

    private void End(out bool send, out bool redraw)
    {
        send = _sent;
        redraw = _redraw;
    }
}
