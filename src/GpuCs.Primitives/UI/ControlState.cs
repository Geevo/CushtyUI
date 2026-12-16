using GpuCs.Platform;

namespace GpuCs.UI;

/// <summary>
/// What a control of the app's own keeps from render to render, with the moments it can act on: keep one per control
/// and give it to its element with <c>Control(state, message)</c> every render. A stack of notices that times them out
/// while nobody is reading one is such a control: it sets <see cref="Due"/>, and holds it while
/// <see cref="Inside"/>; a number with steppers takes the arrow keys before its text does, and repeats while one is
/// held. The hooks run on the app's thread, between renders, and allocate nothing.
/// </summary>
public abstract class ControlState
{
    private bool _sent;
    private bool _redraw;
    private int _running; // hooks running: one may move the focus, which runs another
    private int _node;
    private IControlHost? _host;

    /// <summary>When <see cref="OnTimer"/> runs, on the window's clock; infinity, as at first, for never.</summary>
    public double Due { get; protected set; } = double.PositiveInfinity;

    /// <summary>The window's clock as the hook runs, in seconds.</summary>
    protected double Now { get; private set; }

    /// <summary>The pointer is over the control's element or something in it, or the focus is in it.</summary>
    protected bool Inside { get; private set; }

    /// <summary>The focus is on the control's element or something in it.</summary>
    protected bool Focused { get; private set; }

    /// <summary>The part being pressed, from an <see cref="OnPress"/> that took it until its release.</summary>
    protected int? Held { get; private set; }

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

    /// <summary><see cref="Focused"/> changed, as it does: a field reads what was typed when the focus goes.</summary>
    protected virtual void OnFocus()
    {
    }

    /// <summary>
    /// A key was pressed with the focus in the control, before a text field or anything else in it sees it. Return
    /// true for one the control used: it goes no further.
    /// </summary>
    protected virtual bool OnKey(int key, KeyModifiers modifiers) => false;

    /// <summary>
    /// The element in it made with <c>ClickPart(part)</c> was pressed. Return true to take the press: the focus stays
    /// where it is, unless this moves it, and <see cref="Held"/> is the part until <see cref="OnRelease"/>.
    /// </summary>
    protected virtual bool OnPress(int part) => false;

    /// <summary>
    /// The press <see cref="OnPress"/> took is over: released, or its element gone or disabled meanwhile.
    /// </summary>
    protected virtual void OnRelease()
    {
    }

    /// <summary>
    /// A screen reader set the value of the element in it that has one (<c>Value</c>). Return true if the control
    /// takes it.
    /// </summary>
    protected virtual bool OnSetValue(double value) => false;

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

    /// <summary>
    /// From a hook: moves the focus to the control's <c>MainPart()</c>, or to its element if it has none.
    /// </summary>
    protected void FocusMainPart() => _host?.FocusMainPart(_node);

    internal void FireRendered(IControlHost host, int node, bool inside, bool focused)
    {
        Begin(host, node);
        Inside = inside;
        Focused = focused;
        OnRendered();
        End();
    }

    internal void FireInside(IControlHost host, int node, bool inside)
    {
        if (inside == Inside)
        {
            return;
        }

        Begin(host, node);
        Inside = inside;
        OnInside();
        End();
    }

    internal void FireFocus(IControlHost host, int node, bool focused)
    {
        if (focused == Focused)
        {
            return;
        }

        Begin(host, node);
        Focused = focused;
        OnFocus();
        End();
    }

    internal bool FireKey(IControlHost host, int node, int key, KeyModifiers modifiers)
    {
        Begin(host, node);
        bool used = OnKey(key, modifiers);
        End();
        return used;
    }

    internal bool FirePress(IControlHost host, int node, int part)
    {
        Begin(host, node);
        Held = part;
        bool taken = OnPress(part);
        if (!taken)
        {
            Held = null;
        }

        End();
        return taken;
    }

    internal void FireRelease(IControlHost host, int node)
    {
        Begin(host, node);
        Held = null;
        OnRelease();
        End();
    }

    internal bool FireSetValue(IControlHost host, int node, double value)
    {
        Begin(host, node);
        bool taken = OnSetValue(value);
        End();
        return taken;
    }

    internal void FireTimer(IControlHost host, int node)
    {
        Begin(host, node);
        OnTimer();
        End();
    }

    internal void FireClick(IControlHost host, int node, int part)
    {
        Begin(host, node);
        OnClick(part);
        End();
    }

    private void Begin(IControlHost host, int node)
    {
        _running++;
        _host = host;
        _node = node;
        Now = host.Now;
    }

    // What the hooks asked for is done once the outermost is over.
    private void End()
    {
        _running--;
        if (_running > 0)
        {
            return;
        }

        bool send = _sent;
        bool redraw = _redraw;
        _sent = _redraw = false;
        IControlHost host = _host!;
        _host = null;
        host.AfterHook(_node, send, redraw);
    }
}

// What a control's hooks reach of the element tree they run in.
internal interface IControlHost
{
    double Now { get; }

    void AfterHook(int node, bool send, bool redraw);

    void FocusMainPart(int node);
}
