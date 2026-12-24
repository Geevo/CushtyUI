using System.Numerics;
using CushtyUI.Compositing;

namespace CushtyUI;

/// <summary>
/// What stays in place or goes along as something scrolls sideways: a table's titles with its rows, and the cells
/// pinned at the start and the end of each row.
/// </summary>
internal sealed class PinnedCells(Nodes nodes, Sender sender)
{
    /// <summary>
    /// What goes sideways with the scroller beside it does so on the render thread: a table's titles stay over their
    /// columns.
    /// </summary>
    public void Follow(int scroller)
    {
        int source = ScrollsSideways(scroller) ? scroller + 1 : 0;
        for (int node = nodes[nodes[scroller].Parent].FirstChild; node >= 0; node = nodes[node].NextSibling)
        {
            // One that goes with another scroller beside this keeps to it.
            if (!nodes[node].Layout.FollowsSideways || (source == 0 && nodes[node].SentScrollFollow != scroller + 1))
            {
                continue;
            }

            if (nodes[node].SentScrollFollow != source)
            {
                nodes[node].SentScrollFollow = source;
                sender.Send(CompositorCommand.ScrollFollow(node + 1, source, sender.Now));
            }

            PinRows(node);
        }
    }

    public void PinRows(int parent)
    {
        for (int child = nodes[parent].FirstChild; child >= 0; child = nodes[child].NextSibling)
        {
            if (nodes[child].Layout.PinsCells || nodes[child].PinnedCells)
            {
                PinRow(child);
            }
        }
    }

    /// <summary>A row's pinned cells stay put as it scrolls sideways and the rest are clipped between them.</summary>
    public void PinRow(int row)
    {
        LayoutStyle layout = nodes[row].Layout;
        int cells = 0;
        for (int cell = nodes[row].FirstChild; cell >= 0; cell = nodes[cell].NextSibling)
        {
            cells += nodes[cell].Layout.Absolute ? 0 : 1;
        }

        int start = Math.Min(layout.PinnedAtStart, cells);
        int end = Math.Min(layout.PinnedAtEnd, cells - start);
        int scroller = layout.PinsCells ? SidewaysScroller(row) + 1 : 0;
        PinCells(row, scroller, start, end, cells);
        nodes[row].PinnedCells = layout.PinsCells;
    }

    // The scroller a row's cells go sideways in: what it's in, or the one that moves what it's in; -1 for none.
    private int SidewaysScroller(int row)
    {
        int parent = nodes[row].Parent;
        if (parent < 0 || !nodes[parent].Layout.FollowsSideways)
        {
            return parent >= 0 && ScrollsSideways(parent) ? parent : -1;
        }

        int beside = nodes[parent].Parent >= 0 ? nodes[nodes[parent].Parent].FirstChild : -1;
        while (beside >= 0 && !ScrollsSideways(beside))
        {
            beside = nodes[beside].NextSibling;
        }

        return beside;
    }

    // A row's cells, or the titles, in the order shown: the first start of them held at the start, the last end at
    // the end, and the others clipped to between where those end and begin.
    private void PinCells(int row, int scroller, int start, int end, int columns)
    {
        const float Open = 1e7f; // no column pinned on that side: nothing clipped there
        // Right to left the first cells are the ones at the right, held where the compositor holds the last.
        bool turned = nodes[row].Mirrors;
        float startEdge = -Open, endEdge = Open;
        int place = 0;
        for (int cell = nodes[row].FirstChild; cell >= 0 && place < columns; cell = nodes[cell].NextSibling)
        {
            if (nodes[cell].Layout.Absolute)
            {
                continue;
            }

            bool lastAtStart = place == start - 1, firstAtEnd = place == columns - end;
            if (turned ? firstAtEnd : lastAtStart)
            {
                startEdge = nodes[cell].Rect.Right;
            }

            if (turned ? lastAtStart : firstAtEnd)
            {
                endEdge = nodes[cell].Rect.X;
            }

            place++;
        }

        place = 0;
        for (int cell = nodes[row].FirstChild; cell >= 0 && place < columns; cell = nodes[cell].NextSibling)
        {
            if (nodes[cell].Layout.Absolute)
            {
                continue;
            }

            ScrollFollowMode mode = ScrollFollowMode.Under;
            if (place < start)
            {
                mode = turned ? ScrollFollowMode.PinEnd : ScrollFollowMode.PinStart;
            }
            else if (place >= columns - end)
            {
                mode = turned ? ScrollFollowMode.PinStart : ScrollFollowMode.PinEnd;
            }

            place++;
            int source = scroller;
            Vector2 limits = mode == ScrollFollowMode.Under ? new Vector2(startEdge, endEdge) : default;
            ref Node node = ref nodes[cell];
            bool same = node.SentPin == mode && node.SentPinLimits == limits;
            if (node.SentScrollFollow == source && (source == 0 || same))
            {
                continue;
            }

            node.SentScrollFollow = source;
            node.SentPin = mode;
            node.SentPinLimits = limits;
            sender.Send(CompositorCommand.ScrollFollow(cell + 1, source, sender.Now, mode, limits.X, limits.Y));
        }
    }

    private bool ScrollsSideways(int node) => (nodes[node].Layout.Scroll & ScrollMode.Horizontal) != 0;
}
