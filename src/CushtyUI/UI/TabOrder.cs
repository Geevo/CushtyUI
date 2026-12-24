namespace CushtyUI;

/// <summary>
/// The order Tab goes in. Stops with a positive <c>TabIndex</c> come first, lowest first, then the rest in page order;
/// one with a negative index is never a stop. Inside a <c>TabGroup</c> the same holds among its own stops, and the
/// group sits in the order round it as one. A group the arrows go between is one stop.
/// </summary>
internal sealed class TabOrder(Nodes nodes, RovingGroups groups, IFocusable focusable)
{
    // The tab groups deep a stop's place is worked out through; deeper ones count as none.
    private const int MaxDepth = 16;

    // Each element's place in the walk last made, which IsBefore orders by.
    private int[] _position = [];

    /// <summary>
    /// The stop after <paramref name="from"/> (or before it, <paramref name="backward"/>), from
    /// <paramref name="root"/> up to <paramref name="end"/> (-1 for the rest of the page), going round at the ends.
    /// <paramref name="fromGroup"/> is the group it's in or is, -1 for none. -1 where there's no other stop.
    /// </summary>
    public int Next(int from, int fromGroup, int root, int end, bool backward)
    {
        if (_position.Length < nodes.Capacity)
        {
            _position = new int[nodes.Capacity];
        }

        // The first walk numbers the elements and finds where the focus is in the order; the second picks the stop
        // before or after it.
        var search = new Search { Current = -1, Target = -1, Wrap = -1, TargetPlace = -1, WrapPlace = -1 };
        Walk(from, fromGroup, root, end, backward, ref search, picks: false);
        Walk(from, fromGroup, root, end, backward, ref search, picks: true);
        return search.Target >= 0 ? search.Target : search.Wrap;
    }

    /// <summary>Lets go of memory a page no longer there needed.</summary>
    public void Trim()
    {
        if (_position.Length > nodes.Capacity)
        {
            _position = [];
        }
    }

    // What the walks have found. Each stop is compared by the element that holds its place in the order, a group's
    // first item for a group.
    private struct Search
    {
        public int Current;
        public int Target, TargetPlace;
        public int Wrap, WrapPlace; // the first stop, or the last going back
    }

    private void Walk(int from, int fromGroup, int root, int end, bool backward, ref Search search, bool picks)
    {
        int lastGroup = -1, position = 0;
        for (int node = root; node >= 0 && node != end; node = nodes.Next(node))
        {
            position++;
            _position[node] = position;
            if (!focusable.TakesFocus(node))
            {
                continue;
            }

            if (focusable.TabIndexOf(node) < 0)
            {
                // Tab from what isn't a stop goes on after it.
                if (node == from)
                {
                    search.Current = node;
                }

                continue;
            }

            int group = groups.Of(node);
            if (group >= 0 && group == lastGroup)
            {
                continue; // a group's other items: it was one stop
            }

            lastGroup = group >= 0 ? group : lastGroup;
            if (node == from)
            {
                search.Current = node;
            }
            else if (group >= 0 && group == fromGroup)
            {
                // Back from anywhere in a group leaves it; on goes to the fields after the item the focus is on.
                search.Current = backward ? node : PlaceIn(group, from, node);
            }
            else if (picks)
            {
                Consider(node, group, backward, ref search);
            }
        }
    }

    // Where the focus is in a group: its item, or for a list that has the focus itself, the row it's on.
    private int PlaceIn(int group, int from, int first)
    {
        if (from != group)
        {
            return from;
        }

        return focusable.CurrentRowOf(group) is >= 0 and int row ? row : first;
    }

    private void Consider(int node, int group, bool backward, ref Search search)
    {
        if (search.Wrap < 0 || (backward ? IsBefore(search.WrapPlace, node) : IsBefore(node, search.WrapPlace)))
        {
            search.Wrap = group >= 0 ? groups.EntryOf(group) : node;
            search.WrapPlace = node;
        }

        if (search.Current < 0)
        {
            return;
        }

        bool ahead = backward ? IsBefore(node, search.Current) : IsBefore(search.Current, node);
        bool nearer = search.Target < 0
            || (backward ? IsBefore(search.TargetPlace, node) : IsBefore(node, search.TargetPlace));
        if (ahead && nearer)
        {
            search.Target = group >= 0 ? groups.EntryOf(group) : node;
            search.TargetPlace = node;
        }
    }

    // Whether stop comes before other. Each is a chain from its outermost tab group down to itself; where the chains
    // first differ, the two elements there are ordered as stops are, positive TabIndex first, lowest first, then by
    // place in the page. A group comes before what's inside it.
    private bool IsBefore(int stop, int other)
    {
        Span<int> chain = stackalloc int[MaxDepth + 1];
        Span<int> otherChain = stackalloc int[MaxDepth + 1];
        int length = ChainOf(stop, chain), otherLength = ChainOf(other, otherChain);
        int level = 0;
        while (level < length && level < otherLength && chain[level] == otherChain[level])
        {
            level++;
        }

        if (level == length || level == otherLength)
        {
            return length < otherLength;
        }

        int first = chain[level], second = otherChain[level];
        int index = Math.Max(0, focusable.TabIndexOf(first));
        int otherIndex = Math.Max(0, focusable.TabIndexOf(second));
        if (index == otherIndex)
        {
            return _position[first] < _position[second];
        }

        return index > 0 && (otherIndex == 0 || index < otherIndex);
    }

    // Fills chain with the element's tab groups, outermost first, then the element; gives the length.
    private int ChainOf(int node, Span<int> chain)
    {
        int depth = 0;
        for (int up = nodes[node].Parent; up >= 0; up = nodes[up].Parent)
        {
            if (focusable.IsTabGroup(up) && depth < MaxDepth)
            {
                depth++;
            }
        }

        int length = depth + 1;
        chain[depth] = node;
        int at = depth;
        for (int up = nodes[node].Parent; up >= 0 && at > 0; up = nodes[up].Parent)
        {
            if (focusable.IsTabGroup(up))
            {
                at--;
                chain[at] = up;
            }
        }

        return length;
    }
}
