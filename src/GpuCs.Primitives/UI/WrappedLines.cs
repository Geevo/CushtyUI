namespace GpuCs.UI;

/// <summary>The lines a wrapping row or column breaks its children into, how deep they are and how long each child is.
/// </summary>
internal sealed class WrappedLines(Nodes nodes, ChildRoom room)
{
    /// <summary>Laid out in a wrapping container's lines (not taken out of flow, a popup or a text run).</summary>
    public bool Holds(int child) =>
        !nodes[child].Layout.Absolute
        && !nodes[child].Overlay
        && !nodes[child].IsSpan
        && !nodes[child].TabIndicator;

    public float MainOf(int child, bool row, float line)
    {
        ref Node node = ref nodes[child];
        Length length = row ? node.Layout.Width : node.Layout.Height;
        return LayoutRules.SizeIn(length, line, row ? node.Measured.X : node.Measured.Y, stretch: false);
    }

    public float CrossOf(int child, bool row) => row ? nodes[child].Measured.Y : nodes[child].Measured.X;

    /// <summary>
    /// The first child of the next line after the line starting at <paramref name="first"/>, a line being at most
    /// <paramref name="limit"/> long.
    /// </summary>
    public int EndOf(int first, bool row, float limit, float gap, out float length, out float depth, out float grow)
    {
        length = depth = grow = 0;
        int count = 0, child = first;
        for (; child >= 0; child = nodes[child].NextSibling)
        {
            if (!Holds(child))
            {
                continue;
            }

            float main = MainOf(child, row, limit);
            if (count > 0 && length + gap + main > limit + 0.01f)
            {
                break;
            }

            length += (count > 0 ? gap : 0) + main;
            depth = MathF.Max(depth, CrossOf(child, row));
            grow += LayoutRules.GrowWeight(ref nodes[child].Layout, row);
            count++;
        }

        return child;
    }

    // How many lines a wrapping container's children take at a line length of `limit`.
    private int LinesAt(int node, bool row, float limit)
    {
        int lines = 0;
        for (int lineStart = nodes[node].FirstChild; lineStart >= 0;)
        {
            int next = EndOf(lineStart, row, limit, nodes[node].Layout.Gap, out _, out _, out _);
            if (next == lineStart)
            {
                break;
            }

            lines++;
            lineStart = next;
        }

        return lines;
    }

    /// <summary>
    /// The line length a balanced wrapping container breaks at: the shortest that takes no more lines than <paramref
    /// name="limit"/> does, found by halving to a tenth of a px.
    /// </summary>
    public float BalancedLimit(int node, bool row, float limit)
    {
        if (!nodes[node].Layout.Balance)
        {
            return limit;
        }

        int lines = LinesAt(node, row, limit);
        if (lines <= 1)
        {
            return limit;
        }

        float lo = 0;
        for (int child = nodes[node].FirstChild; child >= 0; child = nodes[child].NextSibling)
        {
            if (Holds(child))
            {
                lo = MathF.Max(lo, MainOf(child, row, limit));
            }
        }

        float hi = limit;
        if (lo >= hi)
        {
            return limit;
        }

        while (hi - lo > 0.1f)
        {
            float mid = (lo + hi) * 0.5f;
            if (LinesAt(node, row, mid) <= lines)
            {
                hi = mid;
            }
            else
            {
                lo = mid;
            }
        }

        return hi;
    }

    /// <summary>How deep a wrapping container's lines are at a line length of <paramref name="limit"/>.</summary>
    public float DepthAt(int node, bool row, float limit)
    {
        ref LayoutStyle layout = ref nodes[node].Layout;
        limit = BalancedLimit(node, row, limit);
        float total = 0;
        int lines = 0;
        for (int lineStart = nodes[node].FirstChild; lineStart >= 0;)
        {
            int next = EndOf(lineStart, row, limit, layout.Gap, out _, out float depth, out _);
            if (next == lineStart)
            {
                break;
            }

            total += depth;
            lines++;
            lineStart = next;
        }

        return lines > 1 ? total + (layout.RowGap * (lines - 1)) : total;
    }

    /// <summary>
    /// A child's length along a wrapped line: its own and its share of what the line leaves, held to its least and
    /// most.
    /// </summary>
    public float LengthOf(int childIndex, bool row, float free, float growTotal, float limit)
    {
        ref LayoutStyle childLayout = ref nodes[childIndex].Layout;
        float size = MainOf(childIndex, row, limit), grow = LayoutRules.GrowWeight(ref childLayout, row);
        if (grow > 0 && free > 0)
        {
            size += free * grow / growTotal;
        }

        // A max as a share of the parent (an image as wide as the text at most) holds here too.
        size = row
            ? LayoutRules.Clamp(size, childLayout.MinWidth, room.MaxAlong(childIndex, width: true))
            : LayoutRules.Clamp(size, childLayout.MinHeight, room.MaxAlong(childIndex, width: false));
        if (size > limit && (grow > 0 || room.WrapsAlong(childIndex, row)))
        {
            size = MathF.Max(0, limit);
        }

        return size;
    }
}
