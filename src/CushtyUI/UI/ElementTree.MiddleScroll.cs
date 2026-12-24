using System.Numerics;
using CushtyUI.Compositing;

namespace CushtyUI;

// What the middle button scrolls: the tree finds the scroller under the press and sends it on, a frame at a time, and
// MiddleScroll says how fast.
internal sealed partial class ElementTree<TMsg>
{
    /// <summary>The middle press that scrolls, if one does.</summary>
    public MiddleScroll MiddleScroll { get; } = new();

    /// <summary>
    /// A middle press at a window point: the innermost scroller there with more to show starts scrolling with the
    /// pointer. False where nothing under it scrolls.
    /// </summary>
    public bool MiddleScrollStart(int hitVisualId, float x, float y, PresentationSnapshot snapshot)
    {
        for (int index = _nodes.OfVisual(hitVisualId); index >= 0; index = _nodes[index].Parent)
        {
            ref Node node = ref _nodes[index];
            if (node.Disabled || node.Inert || node.Layout.Scroll == ScrollMode.None || !node.HasSentExtent)
            {
                continue;
            }

            if (!snapshot.TryGetBounds(index + 1, out RectF rect))
            {
                continue;
            }

            Vector2 extent = ScrollbarInput.ExtentOf(ref node);
            ScrollMode axes = ScrollMode.None;
            if ((node.Layout.Scroll & ScrollMode.Horizontal) != 0 && extent.X > rect.Width + 0.5f)
            {
                axes |= ScrollMode.Horizontal;
            }

            if ((node.Layout.Scroll & ScrollMode.Vertical) != 0 && extent.Y > rect.Height + 0.5f)
            {
                axes |= ScrollMode.Vertical;
            }

            if (axes == ScrollMode.None)
            {
                if (node.Overlay)
                {
                    return false; // a popup's press stays in it
                }

                continue;
            }

            MiddleScroll.Start(index, node.Key, axes, new Vector2(x, y));
            return true;
        }

        return false;
    }

    /// <summary>
    /// A frame of scrolling with the middle button, <paramref name="dt"/> seconds since the last: the scroller moves
    /// towards the pointer, faster the farther it is past the dead zone. False once it has ended, or its scroller has
    /// gone.
    /// </summary>
    public bool MiddleScrollStep(float dt, double now)
    {
        if (!MiddleScroll.Active)
        {
            return false;
        }

        int scroller = MiddleScroll.Scroller;
        if (scroller >= _nodes.HighWater || !_nodes[scroller].Alive || _nodes[scroller].Key != MiddleScroll.ScrollerKey)
        {
            MiddleScroll.End();
            return false;
        }

        Vector2 speed = MiddleScroll.Speed;
        if (speed != Vector2.Zero)
        {
            Now = now;
            LastCommands = 0;
            Send(CompositorCommand.ScrollWithin(scroller + 1, speed.X * dt, speed.Y * dt, now));
        }

        return true;
    }
}
