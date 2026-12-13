using System.Numerics;
using GpuCs.Compositing;

namespace GpuCs.UI;

// Scrolling with the middle button, as Windows apps do: a middle press over something that scrolls marks where it was
// pressed, and the farther the pointer goes from there the faster it scrolls that way, each frame, until a click, a
// key or the wheel. Held while moved, it ends when let go.
public sealed partial class ElementTree<TMsg>
{
    /// <summary>How far the pointer goes from where it was pressed before anything scrolls (logical px).</summary>
    public const float MiddleScrollDeadZone = 12;

    // The scroller it moves (-1 for none), the key of the element there when it began, the axes it moves along, where
    // the button went down, where the pointer is, and whether the button is still held and has gone past the dead zone.
    private int _middleScroller = -1;
    private long _middleScrollerKey;
    private ScrollMode _middleAxes;
    private Vector2 _middleOrigin, _middlePointer;
    private bool _middleHeld, _middleDragged;

    /// <summary>Whether a middle press is scrolling something.</summary>
    public bool MiddleScrolling => _middleScroller >= 0;

    /// <summary>Where the middle button went down to scroll (window, logical px).</summary>
    public Vector2 MiddleScrollOrigin => _middleOrigin;

    /// <summary>The axes the middle press scrolls: those its scroller scrolls and has more content along.</summary>
    public ScrollMode MiddleScrollAxes => _middleAxes;

    /// <summary>
    /// A middle press at a window point: the innermost scroller there with more to show starts scrolling with the
    /// pointer. False where nothing under it scrolls.
    /// </summary>
    public bool MiddleScrollStart(int hitVisualId, float x, float y, PresentationSnapshot snapshot)
    {
        for (int index = NodeOf(hitVisualId); index >= 0; index = _nodes[index].Parent)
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

            Vector2 extent = DocumentExtent(ref node);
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

            _middleScroller = index;
            _middleScrollerKey = node.Key;
            _middleAxes = axes;
            _middleOrigin = _middlePointer = new Vector2(x, y);
            _middleHeld = true;
            _middleDragged = false;
            return true;
        }

        return false;
    }

    /// <summary>The pointer moved while the middle press scrolls.</summary>
    public void MiddleScrollMove(float x, float y)
    {
        _middlePointer = new Vector2(x, y);
        if (_middleHeld && Vector2.Distance(_middlePointer, _middleOrigin) > MiddleScrollDeadZone)
        {
            _middleDragged = true;
        }
    }

    /// <summary>
    /// The middle button let go: dragged while held, the scrolling ends; pressed and let go where it was, it goes on
    /// until a click. True if it ended.
    /// </summary>
    public bool MiddleScrollRelease()
    {
        _middleHeld = false;
        if (_middleScroller < 0 || !_middleDragged)
        {
            return false;
        }

        MiddleScrollEnd();
        return true;
    }

    /// <summary>Ends scrolling with the middle button.</summary>
    public void MiddleScrollEnd()
    {
        _middleScroller = -1;
        _middleHeld = _middleDragged = false;
    }

    /// <summary>
    /// A frame of scrolling with the middle button, <paramref name="dt"/> seconds since the last: the scroller moves
    /// towards the pointer, faster the farther it is past the dead zone. False once it has ended, or its scroller has
    /// gone.
    /// </summary>
    public bool MiddleScrollStep(float dt, double now)
    {
        int scroller = _middleScroller;
        if (scroller < 0)
        {
            return false;
        }

        if (scroller >= _highWater || !_nodes[scroller].Alive || _nodes[scroller].Key != _middleScrollerKey)
        {
            MiddleScrollEnd();
            return false;
        }

        Vector2 away = _middlePointer - _middleOrigin;
        float dx = (_middleAxes & ScrollMode.Horizontal) != 0 ? MiddleScrollSpeed(away.X) : 0;
        float dy = (_middleAxes & ScrollMode.Vertical) != 0 ? MiddleScrollSpeed(away.Y) : 0;
        if (dx != 0 || dy != 0)
        {
            _now = now;
            LastCommands = 0;
            Send(CompositorCommand.ScrollWithin(scroller + 1, dx * dt, dy * dt, now));
        }

        return true;
    }

    // Logical px a second for a pointer this far from where it was pressed: none in the dead zone, then quicker the
    // farther past it, about 400 a second 50 px past and 2,800 at 200.
    private static float MiddleScrollSpeed(float distance)
    {
        float past = MathF.Abs(distance) - MiddleScrollDeadZone;
        if (past <= 0)
        {
            return 0;
        }

        return MathF.Sign(distance) * past * 6 * (1 + (past / 150));
    }
}
