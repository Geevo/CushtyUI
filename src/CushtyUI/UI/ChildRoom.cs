namespace CushtyUI;

/// <summary>
/// The room the children of a row or a column ask for along it, and how they share what's over or give way where it's
/// short.
/// </summary>
internal sealed class ChildRoom(Nodes nodes)
{
    /// <summary>
    /// Where a child's size along the main axis starts before growing: its measured size, or a fixed size it grows from
    /// (CSS's flex-basis), which its min doesn't raise until the space is shared (Width(0).Grow() shares by weight).
    /// </summary>
    public float Basis(int childIndex, bool row, bool byContent = false)
    {
        ref Node child = ref nodes[childIndex];
        Length main = row ? child.Layout.Width : child.Layout.Height;
        if (main.Kind == SizeKind.OfParent && !(byContent && SizedByContent(child.Parent)))
        {
            return main.Value * Inner(child.Parent, width: row);
        }

        if (child.Layout.GrowFromZero && child.Layout.Grow > 0 && !byContent)
        {
            return 0;
        }

        if (main.Kind == SizeKind.Fixed && child.Layout.Grow > 0)
        {
            return main.Value;
        }

        float measured = row ? child.Measured.X : child.Measured.Y;
        float max = MaxAlong(childIndex, width: row);
        return max > 0 ? MathF.Min(measured, max) : measured;
    }

    /// <summary>
    /// A child's max width or height: its own, or a share of its parent's content box (maxHeightOfParent: 0.55f, CSS's
    /// max-height: 55%), whichever is less, 0 for none. The parent's box is known only once it's placed, so a share
    /// holds where the parent arranges the child, not in what the child measures.
    /// </summary>
    public float MaxAlong(int childIndex, bool width)
    {
        ref Node child = ref nodes[childIndex];
        float max = width ? child.Layout.MaxWidth : child.Layout.MaxHeight;
        float share = width ? child.Layout.MaxWidthOfParent : child.Layout.MaxHeightOfParent;
        if (share <= 0 || child.Parent < 0)
        {
            return max;
        }

        float ofParent = Inner(child.Parent, width) * share;
        return max > 0 ? MathF.Min(max, ofParent) : MathF.Max(ofParent, 0.01f);
    }

    // A placed parent's content box along an axis.
    private float Inner(int index, bool width)
    {
        ref Node parent = ref nodes[index];
        return MathF.Max(0, width
            ? parent.Rect.Width - parent.Layout.Padding.Horizontal
            : parent.Rect.Height - parent.Layout.Padding.Vertical);
    }

    // A column as tall as its children: a share of its height would be a share of itself, so CSS takes it as auto.
    private bool SizedByContent(int column) => nodes[column].Layout.Height.Kind == SizeKind.Auto;

    /// <summary>
    /// Marks the growing children whose share would take them past their max size, which then take only that, and
    /// returns the space left for the rest, with growTotal less the capped ones' weight. Each capped child gives more
    /// to the rest, so it repeats until no share passes a max (at most once per child).
    /// </summary>
    public float Cap(int node, bool row, float free, ref float growTotal, bool byContent)
    {
        for (int childIndex = nodes[node].FirstChild; childIndex >= 0; childIndex = nodes[childIndex].NextSibling)
        {
            nodes[childIndex].GrowCapped = false;
        }

        bool capped = true;
        while (capped && growTotal > 0)
        {
            capped = false;
            for (int childIndex = nodes[node].FirstChild; childIndex >= 0; childIndex = nodes[childIndex].NextSibling)
            {
                ref Node child = ref nodes[childIndex];
                if (child.GrowCapped || child.Layout.Absolute || child.IsSpan || child.Overlay || child.TabIndicator)
                {
                    continue;
                }

                float grow = LayoutRules.GrowWeight(ref child.Layout, row);
                float max = MaxAlong(childIndex, width: row);
                float min = row ? child.Layout.MinWidth : child.Layout.MinHeight;
                if (grow <= 0)
                {
                    continue;
                }

                float basis = Basis(childIndex, row, byContent), share = basis + (free * grow / growTotal);
                if (max > 0 && share > max + 0.01f)
                {
                    child.CappedAt = max;
                }
                else if (min > 0 && share < min - 0.01f)
                {
                    child.CappedAt = min;
                }
                else
                {
                    continue;
                }

                child.GrowCapped = true;
                free -= child.CappedAt - basis;
                growTotal -= grow;
                capped = true;
            }
        }

        return MathF.Max(0, free);
    }

    /// <summary>
    /// How far shrinking children give way, as a share of their size, to take up a deficit along the main axis. One
    /// that reaches its min size keeps it, and the others give what it couldn't, as in CSS: a table's columns at their
    /// MinWidth leave the rest of the shortfall to the columns that can still give.
    /// </summary>
    public float ShrinkFactor(int parent, bool row, float deficit, float shrinkTotal, bool byContent)
    {
        float factor = MathF.Min(1, deficit / shrinkTotal);
        for (int pass = 0; pass < 64 && factor < 1; pass++)
        {
            float pinnedGive = 0, freeBasis = 0;
            for (int child = nodes[parent].FirstChild; child >= 0; child = nodes[child].NextSibling)
            {
                ref Node node = ref nodes[child];
                float grow = LayoutRules.GrowWeight(ref node.Layout, row);
                if (node.Layout.Absolute || node.IsSpan || !Shrinks(child, grow, row))
                {
                    continue;
                }

                float basis = Basis(child, row, byContent);
                float least = row ? node.Layout.MinWidth : node.Layout.MinHeight;
                if (basis * (1 - factor) < least)
                {
                    pinnedGive += MathF.Max(0, basis - least);
                }
                else
                {
                    freeBasis += basis;
                }
            }

            float next = freeBasis > 0 ? MathF.Min(1, (deficit - pinnedGive) / freeBasis) : factor;
            if (next <= factor + 1e-6f)
            {
                break;
            }

            factor = next;
        }

        return factor;
    }

    /// <summary>
    /// Whether a child gives up room when its line is short: growable children and text that wraps or ellipsises do, in
    /// proportion to their size. Growable text that does neither keeps its width, as a CSS flex item never shrinks
    /// below its content: shrunk, it drew under the value beside it ("Estimated cost" over "$1,831.70"), where kept, it
    /// runs past the line, which a clip or ElementChecks' text-fit shows.
    /// </summary>
    public bool Shrinks(int child, float grow, bool row)
    {
        ref Node node = ref nodes[child];
        if (node.Layout.KeepsSize)
        {
            return false;
        }

        if (node.Layout.Shrink || ShrinksAlong(child, row))
        {
            return true;
        }

        // A min given below the content's size says how far it may give way, as CSS's min-width: 0.
        bool minGiven = row ? node.Layout.MinWidthGiven : node.Layout.MinHeightGiven;
        float min = row ? node.Layout.MinWidth : node.Layout.MinHeight;
        if (minGiven && min < (row ? node.Measured.X : node.Measured.Y) - 0.01f)
        {
            return true;
        }

        Length along = row ? node.Layout.Width : node.Layout.Height;
        return grow > 0 && !(node.HasText && along.Kind == SizeKind.Auto);
    }

    /// <summary>
    /// How much of its height a list in a dialog gives up before the dialog itself scrolls: down to a few rows. Nothing
    /// for a child that doesn't scroll, or keeps its size.
    /// </summary>
    public float SpareInDialog(int childIndex, bool byContent)
    {
        const float FewRows = 120;
        ref LayoutStyle layout = ref nodes[childIndex].Layout;
        bool scrolls = (layout.Scroll & ScrollMode.Vertical) != 0;
        if (!scrolls || layout.KeepsSize || (layout.Grow <= 0 && !layout.Shrink))
        {
            return 0;
        }

        return MathF.Max(0, Basis(childIndex, row: false, byContent) - MathF.Max(layout.MinHeight, FewRows));
    }

    // Can be narrower than it measured: text that wraps, or text that ends in an ellipsis when cut (as CSS shrinks a
    // flex item whose min-content is nothing).
    private bool ShrinksAlong(int child, bool row) =>
        WrapsAlong(child, row)
        || (row
            && nodes[child].Layout.Width.Kind == SizeKind.Auto
            && nodes[child].HasText
            && nodes[child].TextLayout is { Style.Ellipsis: true });

    /// <summary>
    /// True for text that wraps, or a row that does, as wide as its content, when its width runs along the given axis
    /// (row = horizontal).
    /// </summary>
    public bool WrapsAlong(int child, bool row) =>
        row
        && nodes[child].Layout.Width.Kind == SizeKind.Auto
        && ((nodes[child].HasText && nodes[child].TextLayout is { Style.Wrap: true })
            || nodes[child].Layout is { Wrap: true, Direction: Axis.Row, Grid: false });
}
