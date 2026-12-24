using System.Numerics;
using CushtyUI.Compositing;

namespace CushtyUI;

/// <summary>
/// Where the elements are on the screen now, after scrolling and motion: from what was last presented, or where
/// nothing was, from where they were sent or laid out.
/// </summary>
internal sealed class OnScreen(Nodes nodes, NodeStore<SentEffects> effects)
{
    /// <summary>Whether the element is laid out right to left, its start on the right.</summary>
    public bool RightToLeft(int node) => node >= 0 && nodes[node].RightToLeft;

    /// <summary>What was last presented; with none, nothing is taken to be scrolled or moving.</summary>
    public PresentationSnapshot? Snapshot { get; set; }

    /// <summary>
    /// Where <paramref name="node"/> is, in its own space: before its transforms, which <see cref="ToLocal"/> undoes.
    /// </summary>
    public RectF BoundsOf(int node)
    {
        if (Snapshot != null && Snapshot.TryGetBounds(node + 1, out RectF presented))
        {
            return presented;
        }

        return nodes[node].HasSentRect ? nodes[node].SentRect : nodes[node].Rect;
    }

    /// <summary>A window point in <paramref name="node"/>'s own space, its transforms undone.</summary>
    public Vector2 ToLocal(int node, Vector2 point) =>
        Snapshot != null && Snapshot.TryMapToLocal(node + 1, point.X, point.Y, out Vector2 local) ? local : point;

    /// <summary>Where in <paramref name="node"/>, from its top left, a window point is.</summary>
    public Vector2 PointIn(int node, Vector2 point)
    {
        RectF bounds = BoundsOf(node);
        return ToLocal(node, point) - new Vector2(bounds.X, bounds.Y);
    }

    /// <summary>How far <paramref name="node"/> is scrolled: a virtual list as far as its rows were laid out for.
    /// </summary>
    public Vector2 ScrollOf(int node)
    {
        Vector2 offset = Vector2.Zero;
        if (Snapshot != null && Snapshot.TryGetScrollOffset(node + 1, out Vector2 presented))
        {
            offset = presented;
        }

        if (nodes[node].Virtual)
        {
            offset.Y = nodes[node].ScrollY;
        }

        return offset;
    }

    /// <summary>
    /// How far what element <paramref name="clip"/> clips is from where it was laid out: what the clip has moved and
    /// what it has scrolled. Nothing with no clip (-1).
    /// </summary>
    public Vector2 ShiftIn(int clip)
    {
        if (clip < 0 || Snapshot == null || !Snapshot.TryGetBounds(clip + 1, out RectF presented))
        {
            return default;
        }

        ref Node node = ref nodes[clip];
        Vector2 shift = new(presented.X - node.SentRect.X, presented.Y - node.SentRect.Y);
        if (node.Layout.Scroll != ScrollMode.None && Snapshot.TryGetScrollOffset(clip + 1, out Vector2 scroll))
        {
            shift -= scroll;
        }

        return shift;
    }

    /// <summary>
    /// What's shown of an element's text, top to bottom in its layout's coordinates: the element as presented, cut by
    /// what clips it, its own scroll counted. Before it's presented, its own height from its scroll.
    /// </summary>
    public (float Top, float Bottom) ShownOfText(int index)
    {
        ref Node node = ref nodes[index];
        float scroll = ScrollOf(index).Y;
        if (Snapshot != null && Snapshot.TryGetEntry(index + 1, out PresentationSnapshot.Entry entry))
        {
            RectF shown = entry.Bounds.Intersect(entry.Clip);
            float origin = entry.Bounds.Y + node.Layout.Padding.Top - scroll;
            return shown.Height > 0 ? (shown.Y - origin, shown.Bottom - origin) : (scroll, scroll);
        }

        float window = nodes[0].HasRect ? nodes[0].Rect.Height : node.Rect.Height;
        return (scroll, scroll + MathF.Min(node.Rect.Height, window));
    }

    /// <summary>
    /// Where the whole of an element is in the window, its transforms applied: the part its clips leave and the rest,
    /// and where it would be if it wasn't drawn.
    /// </summary>
    public RectF WholeBoundsOf(int index)
    {
        if (Snapshot == null || !Snapshot.TryGetEntry(index + 1, out PresentationSnapshot.Entry entry))
        {
            return NotDrawnBoundsOf(index);
        }

        if (entry.Transform != 0
            && Snapshot.TryGetToLocal(index + 1, out Matrix3x2 toLocal)
            && Matrix3x2.Invert(toLocal, out Matrix3x2 toScreen))
        {
            return PresentationSnapshot.TransformBounds(toScreen, entry.Bounds);
        }

        return entry.Bounds;
    }

    /// <summary>
    /// Where an element that wasn't drawn (culled, or clipped out whole) would be: its layout scrolled by the scrollers
    /// above it, then moved, scaled or turned as the nearest ancestor that was drawn is, as a Translate()d column
    /// moves a line pinned out of its row.
    /// </summary>
    public RectF NotDrawnBoundsOf(int index)
    {
        ref Node node = ref nodes[index];
        RectF bounds = node.HasSentRect ? node.SentRect : node.Rect;
        if (Snapshot == null)
        {
            return bounds;
        }

        Matrix3x2 toLocal = Matrix3x2.Identity;
        bool transformFound = false;
        for (int above = node.Parent; above >= 0; above = nodes[above].Parent)
        {
            if (nodes[above].Layout.Scroll != ScrollMode.None
                && Snapshot.TryGetScrollOffset(above + 1, out Vector2 offset))
            {
                bounds = new RectF(bounds.X - offset.X, bounds.Y - offset.Y, bounds.Width, bounds.Height);
            }

            if (!transformFound && Snapshot.TryGetToLocal(above + 1, out toLocal))
            {
                transformFound = true;
            }
        }

        if (transformFound && !toLocal.IsIdentity && Matrix3x2.Invert(toLocal, out Matrix3x2 toScreen))
        {
            return PresentationSnapshot.TransformBounds(toScreen, bounds);
        }

        return bounds;
    }

    /// <summary>
    /// The bottom of what the panes and clips above the element leave of it on screen, in its own layout's terms, or
    /// its top if they leave nothing, above and below or to either side: each scroller above moves it by its offset,
    /// each clip cuts it, and each element moved, scaled or turned (Translate) moves it as it's drawn.
    /// </summary>
    public float ShownBottomOf(int index)
    {
        ref Node node = ref nodes[index];

        // What's shown, carried up to the window: through each pane's scroll, clip and move (Translate, Scale,
        // Rotate), and the way from the element to where it's drawn with it, to bring what's shown back.
        RectF shown = node.Rect;
        Matrix3x2 toWindow = Matrix3x2.Identity;
        for (int at = index; at >= 0; at = nodes[at].Parent)
        {
            ref Node above = ref nodes[at];
            if (at != index)
            {
                if (above.Layout.Scroll != ScrollMode.None)
                {
                    Vector2 scrolled = ScrollOf(at);
                    shown = new RectF(shown.X - scrolled.X, shown.Y - scrolled.Y, shown.Width, shown.Height);
                    toWindow *= Matrix3x2.CreateTranslation(-scrolled);
                }

                bool clips = above.Layout.Clip || above.Layout.Scroll != ScrollMode.None || above.Parent < 0;
                if (clips && above.HasRect)
                {
                    shown = shown.Intersect(above.Rect);
                }
            }

            ref readonly SentEffects sent = ref effects[at];
            if (sent.HasTransform && !sent.Transform.IsIdentity)
            {
                Matrix3x2 moved = TransformMatrix(in sent.Transform, above.Rect);
                shown = PresentationSnapshot.TransformBounds(moved, shown);
                toWindow *= moved;
            }
        }

        if (shown.Width <= 0 || shown.Height <= 0 || !Matrix3x2.Invert(toWindow, out Matrix3x2 fromWindow))
        {
            return node.Rect.Y;
        }

        return PresentationSnapshot.TransformBounds(fromWindow, shown).Bottom;
    }

    /// <summary>
    /// Where an element is in the window as laid out, moved by the scrollers above it as last presented
    /// (<paramref name="bounds"/>), and what of that the clips above it leave (returned, empty when none). Transforms
    /// are left out: a native view drawn in an element's place is a rectangle of the system's.
    /// </summary>
    public RectF ShownOf(int index, out RectF bounds)
    {
        ref Node node = ref nodes[index];
        bounds = node.Rect;
        RectF shown = RectF.Infinite;
        for (int at = node.Parent; at >= 0; at = nodes[at].Parent)
        {
            ref Node above = ref nodes[at];
            if (above.Layout.Scroll != ScrollMode.None)
            {
                Vector2 scrolled = ScrollOf(at);
                bounds = new RectF(bounds.X - scrolled.X, bounds.Y - scrolled.Y, bounds.Width, bounds.Height);
                shown = new RectF(shown.X - scrolled.X, shown.Y - scrolled.Y, shown.Width, shown.Height);
            }

            bool clips = above.Layout.Clip || above.Layout.Scroll != ScrollMode.None || above.Parent < 0;
            if (clips && above.HasRect)
            {
                shown = shown.Intersect(above.Rect);
            }

            // A popup is placed in the window after layout, out of what its anchor is in: nothing above it clips it.
            if (above.Overlay)
            {
                break;
            }
        }

        return shown.Intersect(bounds);
    }

    /// <summary>
    /// What of the space <paramref name="container"/>'s content is laid out in may be seen: what the clips above leave,
    /// moved by their scrollers as last presented, and as much again as the window on every side, for what is moving
    /// or scrolls in soon. All of it where that isn't known: nothing presented yet, or something above is transformed.
    /// </summary>
    public RectF MayShowIn(int container)
    {
        if (Snapshot == null || !nodes[0].HasRect)
        {
            return RectF.Infinite;
        }

        RectF shown = RectF.Infinite;
        Vector2 scrolledInAll = default;
        for (int at = container; at >= 0; at = nodes[at].Parent)
        {
            ref Node above = ref nodes[at];
            if (above.TransformGroup || above.Overlay || !above.HasRect)
            {
                return RectF.Infinite;
            }

            if (above.Layout.Scroll != ScrollMode.None)
            {
                Vector2 scrolled = ScrollOf(at);
                scrolledInAll += scrolled;
                shown = new RectF(shown.X - scrolled.X, shown.Y - scrolled.Y, shown.Width, shown.Height);
            }

            if (above.Layout.Clip || above.Layout.Scroll != ScrollMode.None || above.Parent < 0)
            {
                shown = shown.Intersect(above.Rect);
            }
        }

        RectF window = nodes[0].Rect;
        return new RectF(
            shown.X + scrolledInAll.X - window.Width,
            shown.Y + scrolledInAll.Y - window.Height,
            shown.Width + (2 * window.Width),
            shown.Height + (2 * window.Height));
    }

    /// <summary>
    /// Whether an element or anything in it may be seen in <paramref name="area"/> (<see cref="MayShowIn"/> of what
    /// it's in): one transformed, or a popup, may be anywhere.
    /// </summary>
    public bool MayShow(int index, in RectF area)
    {
        ref Node node = ref nodes[index];
        if (node.TransformGroup || node.Overlay || !node.HasSentRect)
        {
            return true;
        }

        RectF rect = node.SentRect;
        if (rect.X < area.Right && rect.Right > area.X && rect.Y < area.Bottom && rect.Bottom > area.Y)
        {
            return true;
        }

        RectF within = AreaIn(index, in area);
        for (int child = node.FirstChild; child >= 0; child = nodes[child].NextSibling)
        {
            if (MayShow(child, in within))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// <paramref name="area"/>, of what element <paramref name="index"/> is in, for what is in the element itself: in a
    /// scroller, moved by as far as it has scrolled.
    /// </summary>
    public RectF AreaIn(int index, in RectF area)
    {
        if (nodes[index].Layout.Scroll == ScrollMode.None)
        {
            return area;
        }

        Vector2 scrolled = ScrollOf(index);
        return new RectF(area.X + scrolled.X, area.Y + scrolled.Y, area.Width, area.Height);
    }

    /// <summary>
    /// Where <paramref name="rect"/>, in the space element <paramref name="index"/> is laid out in, is in the window:
    /// scrolled, and moved, scaled or turned as what the element is in was last drawn.
    /// </summary>
    public RectF ToWindow(int index, RectF rect)
    {
        Vector2 scrolled = ScrolledAbove(index);
        var shown = new RectF(rect.X - scrolled.X, rect.Y - scrolled.Y, rect.Width, rect.Height);
        return TryGetToLocalAbove(index, out Matrix3x2 toLocal) && Matrix3x2.Invert(toLocal, out Matrix3x2 toWindow)
            ? PresentationSnapshot.TransformBounds(toWindow, shown)
            : shown;
    }

    /// <summary>
    /// Where <paramref name="rect"/> in the window is in the space element <paramref name="index"/> is laid out in:
    /// <see cref="ToWindow"/> the other way.
    /// </summary>
    public RectF FromWindow(int index, RectF rect)
    {
        Vector2 scrolled = ScrolledAbove(index);
        RectF local = TryGetToLocalAbove(index, out Matrix3x2 toLocal)
            ? PresentationSnapshot.TransformBounds(toLocal, rect)
            : rect;
        return new RectF(local.X + scrolled.X, local.Y + scrolled.Y, local.Width, local.Height);
    }

    // The mapping of the nearest thing above that was drawn; false where nothing above is moved, scaled or turned.
    private bool TryGetToLocalAbove(int index, out Matrix3x2 toLocal)
    {
        toLocal = Matrix3x2.Identity;
        for (int above = nodes[index].Parent; above >= 0 && Snapshot != null; above = nodes[above].Parent)
        {
            // One made in this update was never drawn, whatever had its place last.
            if (nodes[above].HasSentRect && Snapshot.TryGetToLocal(above + 1, out toLocal))
            {
                return !toLocal.IsIdentity;
            }
        }

        return false;
    }

    /// <summary>
    /// How far the scrollers element <paramref name="index"/> is in have moved it, together: where it was sent, less
    /// this, is where it is in the window, if nothing it is in is moved, scaled or turned (<see cref="ToWindow"/>).
    /// </summary>
    public Vector2 ScrolledAbove(int index)
    {
        Vector2 scrolled = default;
        for (int above = nodes[index].Parent; above >= 0; above = nodes[above].Parent)
        {
            // One made in this update has scrolled nowhere, whatever had its place last.
            if (nodes[above].Layout.Scroll != ScrollMode.None && nodes[above].HasSentRect)
            {
                scrolled += ScrollOf(above);
            }
        }

        return scrolled;
    }

    /// <summary>
    /// Whether an element going from where it was sent to <paramref name="rect"/> is out of sight all the way: near
    /// what may be seen (<see cref="MayShowIn"/>) neither before nor after.
    /// </summary>
    public bool MovesUnseen(int index, in RectF rect)
    {
        ref Node node = ref nodes[index];
        if (node.TransformGroup || node.Overlay || !node.HasSentRect || node.Parent < 0)
        {
            return false;
        }

        RectF area = MayShowIn(node.Parent);
        float top = MathF.Min(rect.Y, node.SentRect.Y);
        float left = MathF.Min(rect.X, node.SentRect.X);
        return top >= area.Bottom
            || left >= area.Right
            || MathF.Max(rect.Bottom, node.SentRect.Bottom) <= area.Y
            || MathF.Max(rect.Right, node.SentRect.Right) <= area.X;
    }

    // An element's transform as the compositor draws it: scaled and turned about its origin, then moved.
    private static Matrix3x2 TransformMatrix(in Transform2D transform, RectF rect)
    {
        var origin = new Vector2(
            rect.X + (rect.Width * transform.OriginX),
            rect.Y + (rect.Height * transform.OriginY));
        Matrix3x2 matrix = Matrix3x2.CreateTranslation(-origin)
            * Matrix3x2.CreateScale(transform.ScaleX, transform.ScaleY)
            * Matrix3x2.CreateRotation(transform.Rotate * (MathF.PI / 180))
            * Matrix3x2.CreateTranslation(origin + new Vector2(transform.TranslateX, transform.TranslateY));
        return matrix;
    }
}
