using GpuCs.Compositing;

namespace GpuCs.UI;

/// <summary>The elements that scroll what's in them: finds the one round another, and scrolls it to a place.</summary>
internal sealed class Scrollers(Nodes nodes, Sender sender)
{
    /// <summary>The nearest element that scrolls at or above <paramref name="node"/>, or -1.</summary>
    public int Above(int node)
    {
        while (node >= 0 && nodes[node].Layout.Scroll == ScrollMode.None)
        {
            node = nodes[node].Parent;
        }

        return node;
    }

    /// <summary>
    /// Scrolls the nearest scroller at or above <paramref name="node"/> no further than it takes to show
    /// <paramref name="area"/>, in window coordinates, or to its middle with <paramref name="centred"/>. Nothing where
    /// there is none.
    /// </summary>
    public void Show(int node, RectF area, bool centred = false)
    {
        int scroller = Above(node);
        if (scroller < 0)
        {
            return;
        }

        RectF origin = nodes[scroller].Rect;
        var inside = new RectF(area.X - origin.X, area.Y - origin.Y, area.Width, area.Height);
        sender.Send(CompositorCommand.Reveal(scroller + 1, inside, sender.Now, centred));
    }
}
