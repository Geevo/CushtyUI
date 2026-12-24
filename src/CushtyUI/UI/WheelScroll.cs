using CushtyUI.Compositing;

namespace CushtyUI;

/// <summary>
/// What the mouse wheel and a touchpad scroll. It sends how far; the render thread animates the offsets.
/// </summary>
internal sealed class WheelScroll(Nodes nodes, Sender sender)
{
    /// <summary>How long the wheel rests before its next event starts a new run, in seconds.</summary>
    public const double Rest = 0.5;

    // The scroller the wheel's run began on, and when its last event came; -1 for none.
    private int _latch = -1;
    private long _latchKey;
    private double _last = double.NegativeInfinity;

    /// <summary>
    /// Scrolls the scroll containers at and above <paramref name="hit"/>: each takes the part of the delta
    /// along the axes it scrolls, nearest first, and the rest goes on to the ones around it. A touchpad's scroll down
    /// over a code block that scrolls sideways moves the page, and only its sideways part moves the block. A run of
    /// events less than <see cref="Rest"/> apart stays on the scroller its first one moved while the
    /// pointer is in it, so a fling down a page isn't caught by a list inside it that comes under the pointer. True if
    /// something scrolled.
    /// </summary>
    public bool Turn(int hit, float dx, float dy, double now)
    {
        bool latched = IsLatched(hit, now, out int start);
        _last = now;
        if (!latched)
        {
            start = hit;
            _latch = -1;
        }

        bool scrolled = false;
        for (int node = start; node >= 0 && (dx != 0 || dy != 0); node = nodes[node].Parent)
        {
            // A disabled pane takes no input: the wheel goes on to what's around it.
            bool takesInput = !nodes[node].Disabled && !nodes[node].Inert;
            ScrollMode mode = takesInput ? nodes[node].Layout.Scroll : ScrollMode.None;
            float scrollX = (mode & ScrollMode.Horizontal) != 0 ? dx : 0;
            float scrollY = (mode & ScrollMode.Vertical) != 0 ? dy : 0;
            // A plain wheel scrolls a sideways-only row (tabs) when nothing around it scrolls down.
            bool turnsSideways = mode == ScrollMode.Horizontal && dx == 0 && !ScrollsDownAbove(node);
            if (turnsSideways)
            {
                scrollX = dy;
            }

            // A popup (a menu, a dialog) is made in the page that opened it but isn't part of it: the wheel over
            // it stops at its edge rather than scrolling the page under it, and the popup away with the page.
            bool lastInPopup = nodes[node].Overlay;
            if (scrollX == 0 && scrollY == 0)
            {
                if (lastInPopup)
                {
                    break;
                }

                continue;
            }

            sender.Send(CompositorCommand.Scroll(node + 1, scrollX, scrollY, now));
            if (!scrolled && !latched)
            {
                _latch = node;
                _latchKey = nodes[node].Key;
            }

            scrolled = true;
            if (turnsSideways || lastInPopup)
            {
                break;
            }

            if (scrollX != 0)
            {
                dx = 0;
            }

            if (scrollY != 0)
            {
                dy = 0;
            }
        }

        return scrolled;
    }

    /// <summary>
    /// The scroller an event's run is latched to: its run hasn't rested, the scroller is still there (not a removed
    /// one's slot taken by another element) and the pointer is still in it.
    /// </summary>
    public bool IsLatched(int hit, double now, out int latch)
    {
        latch = _latch;
        return latch >= 0
            && now - _last < Rest
            && latch < nodes.HighWater
            && nodes[latch].Alive
            && nodes[latch].Key == _latchKey
            && nodes[latch].Layout.Scroll != ScrollMode.None
            && hit >= 0
            && IsIn(hit, latch);
    }

    /// <summary>
    /// Whether the element is the ancestor or inside it without leaving a popup on the way: a popup (a menu, a dialog)
    /// made in a page is drawn over it and isn't part of it for the wheel.
    /// </summary>
    public bool IsIn(int node, int ancestor)
    {
        for (int index = node; index >= 0; index = nodes[index].Parent)
        {
            if (index == ancestor)
            {
                return true;
            }

            if (nodes[index].Overlay)
            {
                return false;
            }
        }

        return false;
    }

    // Whether a pane round the element scrolls down, within the popup it's in: the wheel stops at a popup's edge, so
    // the page that made it doesn't count.
    private bool ScrollsDownAbove(int node)
    {
        for (int at = node; at >= 0 && !nodes[at].Overlay;)
        {
            at = nodes[at].Parent;
            if (at >= 0 && (nodes[at].Layout.Scroll & ScrollMode.Vertical) != 0)
            {
                return true;
            }
        }

        return false;
    }
}
