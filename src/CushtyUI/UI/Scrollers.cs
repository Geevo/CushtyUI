using CushtyUI.Compositing;
using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>
/// The elements that scroll what's in them: finds the one round another, scrolls it to a place or by a key, and stops
/// it where it is.
/// </summary>
internal sealed class Scrollers(Nodes nodes, Sender sender)
{
    /// <summary>PageUp, PageDown and a press on a bar's track go this much of what's shown, keeping a little of it.
    /// </summary>
    public const float PageFraction = 0.9f;

    /// <summary>How far an arrow key scrolls (logical px).</summary>
    public const float LineStep = 40;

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

    /// <summary>
    /// Puts <paramref name="area"/>, in window coordinates, in the middle of the nearest scroller down at or above
    /// <paramref name="node"/> at once: what's on the way there isn't shown, or laid out where it wasn't yet.
    /// </summary>
    public void JumpTo(int node, RectF area)
    {
        int scroller = DownAbove(node);
        if (scroller < 0)
        {
            return;
        }

        RectF view = nodes[scroller].Rect;
        float y = area.Y - view.Y - (view.Height / 2);
        sender.Send(CompositorCommand.ScrollTo(scroller + 1, float.NaN, y, ScrollToMode.Snap, sender.Now));
    }

    /// <summary>The nearest element that scrolls down at or above <paramref name="node"/>, or -1.</summary>
    public int DownAbove(int node)
    {
        while (node >= 0 && (nodes[node].Layout.Scroll & ScrollMode.Vertical) == 0)
        {
            node = nodes[node].Parent;
        }

        return node;
    }

    /// <summary>The first element that scrolls down from <paramref name="node"/> on, in the page's order, or -1.
    /// </summary>
    public int DownFrom(int node)
    {
        while (node >= 0 && (nodes[node].Layout.Scroll & ScrollMode.Vertical) == 0)
        {
            node = nodes.Next(node);
        }

        return node;
    }

    /// <summary>
    /// Scrolls <paramref name="scroller"/> as PageUp, PageDown, Home, End and the arrows up and down do.
    /// </summary>
    public void ByKey(int scroller, int key)
    {
        ref Node node = ref nodes[scroller];
        if (key is Keys.Home or Keys.End && node.VRows is { Count: > 0 } rows && node.SentDocExtent > 0)
        {
            // The start or end of a document longer than the part laid out may be out of it: the next layout moves it.
            bool outside = key == Keys.Home ? node.VOrigin > 0 : node.VOrigin + node.SentExtent.Y < node.SentDocExtent;
            if (outside)
            {
                rows.ShowAtTop(key == Keys.Home ? 0 : rows.Count - 1);
                return;
            }
        }

        float page = MathF.Max(LineStep, node.Rect.Height * PageFraction);
        (float down, ScrollToMode mode) = key switch
        {
            Keys.PageUp => (-page, ScrollToMode.AnimateBy),
            Keys.PageDown => (page, ScrollToMode.AnimateBy),
            Keys.Up => (-LineStep, ScrollToMode.AnimateBy),
            Keys.Down => (LineStep, ScrollToMode.AnimateBy),
            Keys.Home => (0, ScrollToMode.Animate),
            Keys.End => (float.MaxValue, ScrollToMode.Animate),
            _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Not a key that scrolls."),
        };
        sender.Send(CompositorCommand.ScrollTo(scroller + 1, float.NaN, down, mode, sender.Now));
    }

    /// <summary>Scrolls <paramref name="scroller"/> by <paramref name="amount"/> along an axis (0 across, 1 down), on
    /// its spring from where it was last sent.</summary>
    public void Step(int scroller, int axis, float amount)
    {
        float across = axis == 0 ? amount : float.NaN;
        float down = axis == 1 ? amount : float.NaN;
        sender.Send(CompositorCommand.ScrollTo(scroller + 1, across, down, ScrollToMode.AnimateBy, sender.Now));
    }

    /// <summary>
    /// Stops everything that scrolls at and above <paramref name="node"/> where it's drawn now, its spring and any
    /// overscroll let go.
    /// </summary>
    public void Hold(int node)
    {
        for (; node >= 0; node = nodes[node].Parent)
        {
            if (nodes[node].Layout.Scroll != ScrollMode.None)
            {
                sender.Send(CompositorCommand.ScrollTo(node + 1, 0, 0, ScrollToMode.Hold, sender.Now));
            }
        }
    }
}
