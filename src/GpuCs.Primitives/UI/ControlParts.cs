namespace GpuCs.UI;

/// <summary>What the parts of a control need to know of the elements that only the tree does.</summary>
internal interface IControlElements
{
    /// <summary>The state of the control the element is, or null.</summary>
    ControlState? ControlAt(int node);

    /// <summary>The part of the control round it that the element is (<c>ClickPart</c>), or null.</summary>
    int? ClickPartOf(int node);

    /// <summary>Whether the element says it's expanded, or null where it says neither.</summary>
    bool? ExpandedAt(int node);
}

/// <summary>
/// The app's own controls (<see cref="ControlState"/>) and the numbered parts each is made of. A control inside another
/// has parts of its own.
/// </summary>
internal sealed class ControlParts(Nodes nodes, IControlElements elements, IFocusable focusable)
{
    /// <summary>The nearest control round an element, itself included, or -1.</summary>
    public int Around(int node)
    {
        while (node >= 0 && elements.ControlAt(node) is null)
        {
            node = nodes[node].Parent;
        }

        return node;
    }

    /// <summary>Which part of <paramref name="control"/> the element is, or null.</summary>
    public int? NumberOf(int control, int node) =>
        elements.ClickPartOf(node) is { } part && Around(node) == control ? part : null;

    /// <summary>Which part of <paramref name="control"/> an element in it is, or is in, or null.</summary>
    public int? Holding(int control, int node)
    {
        while (node != control && NumberOf(control, node) is null)
        {
            node = nodes[node].Parent;
        }

        return NumberOf(control, node);
    }

    /// <summary>
    /// The part the focus is on or in, or null. The control itself can be one, a field with a popup, only while it has
    /// the focus.
    /// </summary>
    public int? Focused(int control, KeyboardFocus focus)
    {
        if (!focus.IsIn(control))
        {
            return null;
        }

        int node = focus.Node;
        while (node != control && NumberOf(control, node) is null)
        {
            node = nodes[node].Parent;
        }

        bool counts = node != control || node == focus.Node;
        return counts ? NumberOf(control, node) : null;
    }

    /// <summary>The element that is the part, or -1.</summary>
    public int Find(int control, int part)
    {
        int end = nodes.NextOutside(control);
        for (int node = control; node >= 0 && node != end; node = nodes.Next(node))
        {
            if (NumberOf(control, node) == part)
            {
                return node;
            }
        }

        return -1;
    }

    /// <summary>The element that is the part and can have the focus, or -1.</summary>
    public int FindFocusable(int control, int part)
    {
        int end = nodes.NextOutside(control);
        for (int node = control; node >= 0 && node != end; node = nodes.Next(node))
        {
            if (NumberOf(control, node) == part && focusable.TakesFocus(node))
            {
                return node;
            }
        }

        return -1;
    }

    /// <summary>
    /// The part that can have the focus next after <paramref name="from"/> by number, or before it with
    /// <paramref name="step"/> negative; from null, the first or the last. Null where there's none.
    /// </summary>
    public int? After(int control, int? from, int step)
    {
        int? next = null;
        int end = nodes.NextOutside(control);
        for (int node = control; node >= 0 && node != end; node = nodes.Next(node))
        {
            if (NumberOf(control, node) is not { } part || !focusable.TakesFocus(node))
            {
                continue;
            }

            bool beyond = from is not { } start || (step > 0 ? part > start : part < start);
            bool nearer = next is not { } best || (step > 0 ? part < best : part > best);
            if (beyond && nearer)
            {
                next = part;
            }
        }

        return next;
    }

    /// <summary>The first part that is expanded, or null.</summary>
    public int? Expanded(int control)
    {
        int end = nodes.NextOutside(control);
        for (int node = control; node >= 0 && node != end; node = nodes.Next(node))
        {
            if (NumberOf(control, node) is { } part && elements.ExpandedAt(node) == true)
            {
                return part;
            }
        }

        return null;
    }

    /// <summary>Whether a part that can have the focus is expanded; null where it says neither.</summary>
    public bool? IsExpanded(int control, int part)
    {
        int node = FindFocusable(control, part);
        return node >= 0 ? elements.ExpandedAt(node) : null;
    }
}
