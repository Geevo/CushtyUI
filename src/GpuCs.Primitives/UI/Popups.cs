namespace GpuCs.UI;

/// <summary>
/// The popups open now, in tree order, so the last is on top: menus, dialogs, tooltips, scrims and drag previews. It
/// says which holds the keyboard, what a dialog keeps the input from and which one a press outside closes.
/// </summary>
internal sealed class Popups(Nodes nodes)
{
    private readonly List<int> _open = [];

    /// <summary>Every popup of the last update, those that have gone since included.</summary>
    public List<int> Open => _open;

    /// <summary>The topmost that holds the keyboard (<see cref="HoldsKeys"/>), or -1.</summary>
    public int Top
    {
        get
        {
            for (int i = _open.Count - 1; i >= 0; i--)
            {
                if (HoldsKeys(_open[i]))
                {
                    return _open[i];
                }
            }

            return -1;
        }
    }

    /// <summary>Whether one is placed at the caret, and so goes with it.</summary>
    public bool AnyAtCaret
    {
        get
        {
            foreach (int popup in _open)
            {
                if (nodes[popup].Alive && nodes[popup].AtCaret)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>The topmost dialog, or -1.</summary>
    public int TopModal
    {
        get
        {
            for (int i = _open.Count - 1; i >= 0; i--)
            {
                ref Node popup = ref nodes[_open[i]];
                if (popup.Alive && popup.Modal)
                {
                    return _open[i];
                }
            }

            return -1;
        }
    }

    /// <summary>An open popup that holds the keyboard: one with OnDismiss (a menu), or a dialog.</summary>
    public bool HoldsKeys(int popup)
    {
        ref Node node = ref nodes[popup];
        return node.Alive && node.Overlay && (node.HasDismiss || node.Modal);
    }

    /// <summary>Whether <paramref name="node"/> is in the topmost: Escape there closes that, not only the field.
    /// </summary>
    public bool IsInTop(int node) => Top is >= 0 and int top && nodes.IsInside(node, top);

    /// <summary>Whether a dialog is open and <paramref name="node"/> is outside it.</summary>
    public bool IsUnderModal(int node) => TopModal is >= 0 and int modal && !nodes.IsInside(node, modal);

    /// <summary>
    /// The popup a press or wheel on <paramref name="hit"/> closes, or -1. Outside menus opened from each other it is
    /// the outermost of them, which closes the rest. <paramref name="goesOn"/> is true when the press then goes on to
    /// what it hit: in a menu that stays open (a submenu's parent), outside a popup placed at a point, or with
    /// <paramref name="rightClick"/>, a right click that goes on, outside any menu. A <paramref name="wheel"/> never
    /// closes a dialog, and a press only with DismissOnScrim.
    /// </summary>
    public int ClosedFrom(int hit, bool rightClick, bool wheel, out bool goesOn)
    {
        goesOn = false;
        int top = Top;
        if (top < 0 || nodes.IsInside(hit, top))
        {
            return -1;
        }

        if (nodes[top].Modal)
        {
            bool closes = !wheel && nodes[top].DismissOnScrim && nodes[top].HasDismiss;
            return closes ? top : -1;
        }

        int outermost = top;
        for (int around = nodes[top].Parent; around >= 0; around = nodes[around].Parent)
        {
            if (!nodes[around].Overlay)
            {
                continue;
            }

            if (nodes[around].Modal || !nodes[around].HasDismiss)
            {
                break;
            }

            if (nodes.IsInside(hit, around))
            {
                goesOn = nodes[around].PressGoesOn;
                break;
            }

            outermost = around;
        }

        goesOn |= nodes[outermost].HasPoint || (rightClick && nodes[outermost].PressGoesOn);
        return outermost;
    }
}
