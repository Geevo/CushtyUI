using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Motion;
using CushtyUI.Platform;

namespace CushtyUI;

// Scrolling by hand: the wheel, the scrollbars and the keys, each handed to the class that does it.
internal sealed partial class ElementTree<TMsg>
{
    private readonly Scrollers _scrollers;
    private readonly WheelScroll _wheel;
    private readonly ScrollbarInput _scrollbars;

    /// <summary>How long the wheel rests before its next event starts a new run (<see cref="Wheel"/>), in seconds.
    /// </summary>
    public const double WheelLatchRest = WheelScroll.Rest;

    /// <summary>Extra reach outside the bar, so a 6 px thumb is not a 6 px target.</summary>
    public const float ScrollbarHitSlop = ScrollbarInput.HitSlop;

    /// <summary>
    /// PageUp/PageDown and track clicks move by this fraction of the viewport, keeping a little context.
    /// </summary>
    public const float PageFraction = Scrollers.PageFraction;

    /// <summary>Arrow keys scroll by this many logical px.</summary>
    public const float LineStep = Scrollers.LineStep;

    /// <summary>How the thumb widens and lights with the pointer over its bar, when the theme asks it to.</summary>
    public static readonly SpringSpec ScrollbarHoverSpring = ScrollbarInput.HoverSpring;

    /// <summary>True while a scrollbar thumb is held.</summary>
    public bool DraggingScrollbar => _scrollbars.Held >= 0;

    /// <summary>
    /// The scroller whose bar the pointer is over (its node), or -1; followed only when the theme widens or lights one.
    /// </summary>
    public int ScrollbarHovered => _scrollbars.Hovered;

    /// <summary>True if a thumb drag has moved since it was last flushed.</summary>
    public bool ScrollbarDragPending => _scrollbars.IsPending;

    /// <summary>
    /// Scrolls the scroll containers at and above <paramref name="hitVisualId"/>: each takes the part of the delta
    /// along the axes it scrolls, nearest first, and the rest goes on to the ones around it. A touchpad's scroll down
    /// over a code block that scrolls sideways moves the page, and only its sideways part moves the block. A run of
    /// events less than <see cref="WheelLatchRest"/> apart stays on the scroller its first one moved while the
    /// pointer is in it, so a fling down a page isn't caught by a list inside it that comes under the pointer. Only
    /// sends commands: the render thread animates the offsets.
    /// </summary>
    public bool Wheel(int hitVisualId, float dx, float dy, double now)
    {
        Now = now;
        LastCommands = 0;
        return _wheel.Turn(_nodes.OfVisual(hitVisualId), dx, dy, now);
    }

    /// <summary>
    /// Pointer pressed at (<paramref name="x"/>, <paramref name="y"/>) over <paramref name="hitVisualId"/>.
    /// On a scrollbar thumb it starts a drag; on its track it pages towards the pointer. Returns true if
    /// a scrollbar took the press (the element under it must not be pressed).
    /// </summary>
    public bool ScrollbarPointerDown(int hitVisualId, float x, float y, PresentationSnapshot snapshot, double now)
    {
        Now = now;
        LastCommands = 0;
        return _scrollbars.Press(_nodes.OfVisual(hitVisualId), new Vector2(x, y), snapshot, _theme);
    }

    /// <summary>
    /// Whether the window point is on a scrollbar, where a press would take the bar rather than what's under it: the
    /// arrow shows there, not the I-beam of a text field or the hand of a link.
    /// </summary>
    public bool OverScrollbar(int hitVisualId, float x, float y, PresentationSnapshot snapshot) =>
        _scrollbars.IsOver(_nodes.OfVisual(hitVisualId), new Vector2(x, y), snapshot, _theme);

    /// <summary>
    /// Pointer moved, no thumb held: widens and lights the bar it's over, and lets go of the one it left, when the
    /// theme sets <see cref="Theme.ScrollbarHoverThickness"/> or <see cref="Theme.ScrollbarHover"/>. A held thumb
    /// stays lit until it's let go and the pointer moves off it.
    /// </summary>
    public void ScrollbarHover(int hitVisualId, float x, float y, PresentationSnapshot snapshot, double now)
    {
        Now = now;
        _scrollbars.HoverAt(_nodes.OfVisual(hitVisualId), new Vector2(x, y), snapshot, _theme);
    }

    /// <summary>The pointer left the window: the bar it was over goes back to rest.</summary>
    public void ScrollbarHoverLeave(double now)
    {
        Now = now;
        _scrollbars.Leave(_theme);
    }

    /// <summary>
    /// Pointer moved: if a thumb is held, scrolls so the thumb follows the pointer. Returns true while dragging.
    /// </summary>
    public bool ScrollbarPointerMove(float x, float y, double now)
    {
        if (!ScrollbarDragTo(x, y))
        {
            return false;
        }

        LastCommands = 0;
        FlushScrollbarDrag(now);
        return true;
    }

    /// <summary>
    /// Pointer moved while a thumb is held: records where the list should scroll to, without sending
    /// anything. <see cref="FlushScrollbarDrag"/> sends it. Several moves can arrive per frame: the app
    /// records each and flushes once per presented frame, together with the rows for the new offset.
    /// Returns true while dragging.
    /// </summary>
    public bool ScrollbarDragTo(float x, float y) => _scrollbars.DragTo(new Vector2(x, y));

    /// <summary>Sends the recorded thumb-drag offset to the compositor.</summary>
    public void FlushScrollbarDrag(double now)
    {
        Now = now;
        _scrollbars.Flush();
    }

    /// <summary>Ends a thumb drag. Returns true if one was in progress.</summary>
    public bool ScrollbarPointerUp(double now)
    {
        if (!DraggingScrollbar)
        {
            return false;
        }

        Now = now;
        LastCommands = 0;
        return _scrollbars.Release();
    }

    /// <summary>
    /// Stops the scroll containers at and above <paramref name="hitVisualId"/> where they're drawn now, their
    /// springs and any overscroll let go: a touch on a list still moving from a fling holds it there.
    /// </summary>
    public void HoldScroll(int hitVisualId, double now)
    {
        Now = now;
        LastCommands = 0;
        _scrollers.Hold(_nodes.OfVisual(hitVisualId));
    }

    /// <summary>
    /// PageUp/PageDown, Home/End and Up/Down arrows scroll the container holding keyboard focus, else the
    /// one under the pointer (<paramref name="hitVisualId"/>), else the first one in the tree. What's inert or
    /// behind a dialog stays where it is. Returns true if the key scrolled something.
    /// </summary>
    public bool ScrollKey(int key, int hitVisualId, double now)
    {
        if (key is not (Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End or Keys.Up or Keys.Down))
        {
            return false;
        }

        int scroller = _scrollers.DownAbove(_focus.Node);
        if (!KeysReach(scroller))
        {
            scroller = _scrollers.DownAbove(_nodes.OfVisual(hitVisualId));
        }

        if (!KeysReach(scroller))
        {
            scroller = _scrollers.DownFrom(0);
            while (scroller >= 0 && !KeysReach(scroller))
            {
                scroller = _scrollers.DownFrom(_nodes.Next(scroller));
            }
        }

        if (scroller < 0)
        {
            return false;
        }

        Now = now;
        LastCommands = 0;
        _scrollers.ByKey(scroller, key);
        return true;
    }

    private bool KeysReach(int scroller) =>
        scroller >= 0 && !_nodes[scroller].Inert && !_popups.IsUnderModal(scroller);

    // A scroller with Scrollbars(gutter: true) keeps its content out from under its bars: the widest a bar is drawn,
    // and the gap either side of it, goes on the padding of each scroll axis's bar side.
    private Vector2 AddScrollbarGutter(ref LayoutStyle layout)
    {
        if (layout.Scrollbar <= 0)
        {
            return default;
        }

        float widest = MathF.Max(layout.Scrollbar, _theme?.ScrollbarHoverThickness ?? 0);
        float gutter = widest + (2 * Scrollbars.Inset);
        float right = (layout.Scroll & ScrollMode.Vertical) != 0 ? gutter : 0;
        float bottom = (layout.Scroll & ScrollMode.Horizontal) != 0 ? gutter : 0;
        Edges padding = layout.Padding;
        layout.Padding = padding with { End = padding.End + right, Bottom = padding.Bottom + bottom };
        return new Vector2(right, bottom);
    }
}
