using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>What the order of the focus needs to know of the elements that only the tree does.</summary>
internal interface IFocusable
{
    /// <summary>Whether the element can have the focus now.</summary>
    bool TakesFocus(int node);

    /// <summary>The element's <c>TabIndex</c>: 0 in page order, above it first, under it no stop.</summary>
    int TabIndexOf(int node);

    /// <summary>Whether the element is typed in or opens to pick from, so a stop of its own in any group.</summary>
    bool IsEntry(int node);

    /// <summary>Whether the tab indices in the element count among themselves.</summary>
    bool IsTabGroup(int node);

    /// <summary>The element of the row a list of rows is on, or -1 where it has none or it's out of view.</summary>
    int CurrentRowOf(int list);
}

/// <summary>Where a key moves in a group: on or back one, or to its last or first.</summary>
internal readonly record struct GroupStep(bool Forward, bool ToEnd);

/// <summary>The items before and after one in its group, going round, and the group's first and last; -1 for none.
/// </summary>
internal readonly record struct GroupNeighbours(int Previous, int Next, int First, int Last)
{
    /// <summary>The item a step goes to.</summary>
    public int At(GroupStep step)
    {
        if (step.ToEnd)
        {
            return step.Forward ? Last : First;
        }

        return step.Forward ? Next : Previous;
    }
}

/// <summary>
/// The groups whose items the arrow keys go between and Tab goes to as one: radio buttons, tab lists, list boxes and
/// lists of rows (<see cref="Node.Roving"/>).
/// </summary>
internal sealed class RovingGroups(Nodes nodes, IFocusable focusable)
{
    /// <summary>
    /// The group <paramref name="node"/> is an item of, or -1: a field in a list's row or beside a radio button is in
    /// no group, and Tab goes to it.
    /// </summary>
    public int Of(int node)
    {
        if (focusable.IsEntry(node))
        {
            return -1;
        }

        for (int ancestor = nodes[node].Parent; ancestor >= 0; ancestor = nodes[ancestor].Parent)
        {
            if (nodes[ancestor].Roving != Roving.None)
            {
                return ancestor;
            }
        }

        return -1;
    }

    /// <summary>Where Tab enters a group: its selected item, else its first; -1 where it has none.</summary>
    public int EntryOf(int group)
    {
        if (nodes[group].Roving == Roving.List && focusable.CurrentRowOf(group) is >= 0 and int current)
        {
            return current;
        }

        int end = nodes.NextOutside(group), first = -1, selected = -1;
        for (int node = nodes[group].FirstChild; node >= 0 && node != end; node = nodes.Next(node))
        {
            if (!focusable.TakesFocus(node) || focusable.IsEntry(node))
            {
                continue;
            }

            if (nodes[node].RovingStart)
            {
                return node;
            }

            if (nodes[node].Checked && selected < 0)
            {
                selected = node;
            }

            if (first < 0)
            {
                first = node;
            }
        }

        return selected >= 0 ? selected : first;
    }

    /// <summary>
    /// The group's item <paramref name="node"/> is or is in, a tab for the button that closes it; the node itself where
    /// it's in none.
    /// </summary>
    public int ItemOf(int group, int node)
    {
        int item = node;
        for (int ancestor = node; ancestor >= 0 && ancestor != group; ancestor = nodes[ancestor].Parent)
        {
            if (focusable.TakesFocus(ancestor))
            {
                item = ancestor;
            }
        }

        return item;
    }

    /// <summary>
    /// The items round <paramref name="from"/> that take the focus. What an item holds, a tab's close button, is none.
    /// </summary>
    public GroupNeighbours Around(int group, int from)
    {
        int end = nodes.NextOutside(group);
        int previous = -1, next = -1, first = -1, last = -1;
        bool passed = false;
        bool isGroup = nodes[group].Roving != Roving.None; // else a menu or dialog, whose fields the arrows do go to
        bool skipsNoStops = !isGroup && nodes[group].Role != Role.Menu; // a dialog: TabIndex(-1) is no stop
        for (int node = nodes[group].FirstChild; node >= 0 && node != end; node = nodes.Next(node))
        {
            passed |= node == from;
            if (!focusable.TakesFocus(node)
                || (isGroup && (focusable.IsEntry(node) || ItemOf(group, node) != node))
                || (skipsNoStops && focusable.TabIndexOf(node) < 0))
            {
                continue;
            }

            if (first < 0)
            {
                first = node;
            }

            last = node;
            if (node == from)
            {
                continue;
            }

            if (!passed)
            {
                previous = node;
            }
            else if (next < 0)
            {
                next = node;
            }
        }

        return new GroupNeighbours(previous < 0 ? last : previous, next < 0 ? first : next, first, last);
    }

    /// <summary>The group's item that is chosen, or -1.</summary>
    public int SelectedIn(int group)
    {
        int end = nodes.NextOutside(group);
        for (int node = nodes[group].FirstChild; node >= 0 && node != end; node = nodes.Next(node))
        {
            if (nodes[node].HasClick && nodes[node].Checked)
            {
                return node;
            }
        }

        return -1;
    }

    /// <summary>
    /// The tab list Ctrl+Tab works on from <paramref name="from"/>: the one it's in, else the first beside it or one of
    /// its ancestors (a tab list next to its panel), else the window's first; -1 for none.
    /// </summary>
    public int NearestTabList(int from)
    {
        for (int ancestor = from; ancestor >= 0; ancestor = nodes[ancestor].Parent)
        {
            if (nodes[ancestor].Roving == Roving.Tabs)
            {
                return ancestor;
            }

            int parent = nodes[ancestor].Parent;
            for (int child = parent >= 0 ? nodes[parent].FirstChild : -1; child >= 0; child = nodes[child].NextSibling)
            {
                if (nodes[child].Alive && nodes[child].Roving == Roving.Tabs)
                {
                    return child;
                }
            }
        }

        for (int node = 0; node >= 0; node = nodes.Next(node))
        {
            if (nodes[node].Roving == Roving.Tabs)
            {
                return node;
            }
        }

        return -1;
    }

    /// <summary>
    /// Where a key moves in <paramref name="group"/>: all four arrows among radio buttons, left and right in a tab list
    /// or a row of segments, and up and down in one down the page, up and down in a list box, and Home and End in all
    /// but radio buttons. Null for a key that isn't the group's.
    /// </summary>
    public GroupStep? StepFor(int group, int key)
    {
        Roving kind = nodes[group].Roving;
        bool alongX = kind != Roving.Options;
        bool alongY = kind is Roving.Radio or Roving.Options
            || (kind == Roving.Tabs && nodes[group].Layout.Direction == Axis.Column);
        bool hasEnds = kind != Roving.Radio;
        return key switch
        {
            Keys.Right when alongX => new GroupStep(Forward: true, ToEnd: false),
            Keys.Left when alongX => new GroupStep(Forward: false, ToEnd: false),
            Keys.Down when alongY => new GroupStep(Forward: true, ToEnd: false),
            Keys.Up when alongY => new GroupStep(Forward: false, ToEnd: false),
            Keys.Home when hasEnds => new GroupStep(Forward: false, ToEnd: true),
            Keys.End when hasEnds => new GroupStep(Forward: true, ToEnd: true),
            _ => null,
        };
    }
}
