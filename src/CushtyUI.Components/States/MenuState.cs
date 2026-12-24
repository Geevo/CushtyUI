using CushtyUI.Platform;

namespace CushtyUI;

// What an open menu does by itself. Its items are its parts; one that opens a submenu is Expanded or not.
internal sealed class MenuState : ControlState
{
    // How long the pointer rests on an item before its submenu opens, or on another before an open one closes.
    public const double HoverDelay = 0.2;

    private int? _opensNext; // the item rested on, whose submenu opens once the one that was open has gone

    protected override void OnReset() => _opensNext = null;

    // Right opens the focused item's submenu and Left closes it; the rest of the arrows are any popup's.
    protected override bool OnUnusedKey(int key, KeyModifiers modifiers)
    {
        if (key is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
        {
            FocusLetter((char)key);
            return true;
        }

        if (modifiers != KeyModifiers.None)
        {
            return false;
        }

        int? open = ExpandedPart;
        if (key == Keys.Left)
        {
            return open is { } part && DismissPart(part);
        }

        if (key == Keys.Right && open is null && FocusedPart is { } focused && IsExpanded(focused) == false)
        {
            ClickOn(focused);
            return true;
        }

        return false;
    }

    protected override void OnHover()
    {
        bool opens = ExpandedPart is { } open ? Hovered && HoveredPart != open : ClosedSubmenu() is not null;
        Due = opens ? Now + HoverDelay : double.PositiveInfinity;
    }

    // Resting on an item while another's submenu is open closes that one, and then opens its own without a second rest.
    protected override void OnTimer()
    {
        Due = double.PositiveInfinity;
        if (ExpandedPart is { } open)
        {
            _opensNext = DismissPart(open) ? ClosedSubmenu() : null;
        }
        else if (ClosedSubmenu() is { } submenu)
        {
            ClickOn(submenu);
        }
    }

    protected override void OnRendered()
    {
        int? next = _opensNext;
        _opensNext = null;
        if (next is { } submenu && ExpandedPart is null && ClosedSubmenu() == submenu)
        {
            ClickOn(submenu);
        }
    }

    // The item under the pointer, if it has a submenu that isn't open.
    private int? ClosedSubmenu() => HoveredPart is { } part && IsExpanded(part) == false ? part : null;
}

// What a menu bar does by itself. Its titles are its parts, Expanded while their menus are open.
internal sealed class MenuBarState : ControlState
{
    // With a menu open, Left and Right go to the next title's, and its own keys have the rest. On a title, they move
    // along the bar with Home and End, and Down opens it.
    protected override bool OnUnusedKey(int key, KeyModifiers modifiers)
    {
        if (modifiers != KeyModifiers.None)
        {
            return false;
        }

        if (ExpandedPart is { } open)
        {
            if (key is not (Keys.Left or Keys.Right))
            {
                return false;
            }

            if (Beside(open, key) is { } neighbour && neighbour != open)
            {
                FocusPart(neighbour); // where the focus goes back to when that menu closes
                ClickOn(neighbour);
            }

            return true;
        }

        if (FocusedPart is not { } focused)
        {
            return false;
        }

        switch (key)
        {
            case Keys.Down:
                ClickOn(focused);
                return true;
            case Keys.Left or Keys.Right:
                FocusTitle(Beside(focused, key));
                return true;
            case Keys.Home:
                FocusTitle(PartAfter(null, +1));
                return true;
            case Keys.End:
                FocusTitle(PartAfter(null, -1));
                return true;
            default:
                return false;
        }
    }

    // With one menu open, the pointer opens the others as it comes to their titles.
    protected override void OnHover()
    {
        if (ExpandedPart is not null && HoveredPart is { } title && IsExpanded(title) == false)
        {
            ClickOn(title);
        }
    }

    // The next title that way, round from one end to the other.
    private int? Beside(int title, int key)
    {
        int step = key == Keys.Right ? 1 : -1;
        return PartAfter(title, step) ?? PartAfter(null, step);
    }

    private void FocusTitle(int? title)
    {
        if (title is { } part)
        {
            FocusPart(part);
        }
    }
}
