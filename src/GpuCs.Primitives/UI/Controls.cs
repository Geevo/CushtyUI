namespace GpuCs.UI;

/// <summary>
/// The app's own controls on the page: it tells each (<see cref="ControlState"/>) as the pointer or focus comes into
/// it, when its timer is due and what part of it is pressed, and keeps the states the window makes for them.
/// </summary>
/// <param name="nodes">The elements.</param>
/// <param name="sender">The time, which a timer runs at.</param>
/// <param name="pointer">What the pointer is over and pressed.</param>
/// <param name="focus">What has the focus.</param>
/// <param name="popups">A part under a dialog opened while it's held is let go.</param>
/// <param name="elements">Which elements are controls.</param>
/// <param name="parts">And the parts of them.</param>
/// <param name="host">What a control acts on.</param>
internal sealed class Controls(
    Nodes nodes,
    Sender sender,
    Pointer pointer,
    KeyboardFocus focus,
    Popups popups,
    IControlElements elements,
    ControlParts parts,
    IControlHost host)
{
    private readonly List<int> _controls = []; // as of the last render
    private readonly List<ControlState> _spare = []; // made for elements that have gone, for the next ones

    private int _heldPart = -1; // what a control took the press of, until it's let go
    private int _heldControl = -1;
    private int _toldHover = -1; // what the pointer was over when the controls were last told

    private int _toFocusIn = -1; // a part a control asked to focus once a render has made it
    private int _toFocus;

    /// <summary>When the first timer is due, or +inf.</summary>
    public double Due
    {
        get
        {
            double due = double.PositiveInfinity;
            foreach (int node in _controls)
            {
                if (elements.ControlAt(node) is { } control)
                {
                    due = Math.Min(due, control.Due);
                }
            }

            return due;
        }
    }

    /// <summary>An update begins: the controls are those it finds.</summary>
    public void Clear() => _controls.Clear();

    /// <summary>The element is a control.</summary>
    public void Add(int node) => _controls.Add(node);

    /// <summary>
    /// The state an element keeps from render to render without the app, of the kind it asks for: the one it
    /// <paramref name="had"/>, one another element is done with, or a new one. Null for no kind.
    /// </summary>
    public ControlState? Keep(ControlKind? kind, ControlState? had)
    {
        if (kind != null && had != null && kind.Is(had))
        {
            return had;
        }

        ControlState? kept = kind != null ? TakeSpare(kind) ?? kind.Make() : null;
        if (had != null)
        {
            _spare.Add(had);
        }

        return kept;
    }

    private ControlState? TakeSpare(ControlKind kind)
    {
        for (int i = 0; i < _spare.Count; i++)
        {
            ControlState spare = _spare[i];
            if (kind.Is(spare))
            {
                _spare.RemoveAt(i);
                spare.Reset();
                return spare;
            }
        }

        return null;
    }

    /// <summary>Tells the controls that an update is done, and where the pointer and the focus are in them.</summary>
    public void Rendered()
    {
        foreach (int node in _controls)
        {
            elements.ControlAt(node)?.FireRendered(
                host, node, HasPointerOrFocus(node), focus.IsIn(node), parts.Focused(node, focus));
        }
    }

    /// <summary>Tells the controls what the pointer is over, if that has changed since they were last told.</summary>
    public void TellHover()
    {
        if (pointer.Hovered == _toldHover)
        {
            return;
        }

        _toldHover = pointer.Hovered;
        foreach (int node in _controls)
        {
            int over = pointer.IsIn(node) ? pointer.Hovered : -1;
            elements.ControlAt(node)?.FireHover(host, node, over, over >= 0 ? parts.Holding(node, over) : null);
        }
    }

    /// <summary>Tells the controls that the pointer or the focus moved: either counts as being in one.</summary>
    public void TellInside()
    {
        foreach (int node in _controls)
        {
            elements.ControlAt(node)?.FireInside(host, node, HasPointerOrFocus(node));
        }
    }

    /// <summary>Tells the controls that the focus moved.</summary>
    public void TellFocus()
    {
        foreach (int node in _controls)
        {
            elements.ControlAt(node)?.FireFocus(host, node, focus.IsIn(node), parts.Focused(node, focus));
        }
    }

    /// <summary>Tells the controls the focus is in of a press on <paramref name="hit"/>, outside them.</summary>
    public void TellPressOutside(int hit)
    {
        foreach (int node in _controls)
        {
            if (focus.IsIn(node) && !nodes.IsInside(hit, node))
            {
                elements.ControlAt(node)?.FirePressOutside(host, node);
            }
        }
    }

    /// <summary>Runs the hook of each control whose timer is due.</summary>
    public void RunTimers()
    {
        double now = sender.Now;
        foreach (int node in _controls)
        {
            if (elements.ControlAt(node) is not { } control || control.Due > now)
            {
                continue;
            }

            if (node == _heldControl && !IsStillHeld())
            {
                Release();
            }

            if (control.Due <= now)
            {
                sender.Count = 0;
                control.FireTimer(host, node);
            }
        }
    }

    /// <summary>
    /// A press on an element: if it's a part of a control and that acts on the press, the control holds it until
    /// <see cref="Release"/>. False where none took it.
    /// </summary>
    public bool Press(int node, int clicks)
    {
        if (elements.ClickPartOf(node) is not { } part || parts.Around(node) is not (>= 0 and int around))
        {
            return false;
        }

        if (!elements.ControlAt(around)!.FirePress(host, around, part, clicks))
        {
            return false;
        }

        _heldPart = node;
        _heldControl = around;
        return true;
    }

    /// <summary>The part a control holds, if one does, is let go.</summary>
    public void Release()
    {
        int around = _heldControl;
        _heldPart = _heldControl = -1;
        if (around >= 0)
        {
            elements.ControlAt(around)?.FireRelease(host, around);
        }
    }

    /// <summary>A click on a part: the control round it hears which, before the click's own message.</summary>
    public void Click(int node, bool byKey)
    {
        if (elements.ClickPartOf(node) is { } part && parts.Around(node) is >= 0 and int around)
        {
            elements.ControlAt(around)!.FireClick(host, around, part, byKey);
        }
    }

    /// <summary>A control asks for the focus on a part that the next render may make.</summary>
    public void FocusAfterRender(int control, int part)
    {
        _toFocusIn = control;
        _toFocus = part;
    }

    /// <summary>The part a control asked to focus after a render, once; false where none did.</summary>
    public bool TakeFocusAsked(out int control, out int part)
    {
        (control, part) = (_toFocusIn, _toFocus);
        _toFocusIn = -1;
        return control >= 0 && elements.ControlAt(control) is not null;
    }

    private bool HasPointerOrFocus(int node) => pointer.IsIn(node) || focus.IsIn(node);

    // The part is still there, pressed and usable, with no dialog opened over it.
    private bool IsStillHeld() =>
        nodes[_heldPart].Alive
            && pointer.Pressed == _heldPart
            && !nodes[_heldPart].Disabled
            && !popups.IsUnderModal(_heldPart);
}
