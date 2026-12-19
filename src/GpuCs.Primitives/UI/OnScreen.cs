using System.Numerics;
using GpuCs.Compositing;

namespace GpuCs.UI;

/// <summary>
/// Where the elements are on the screen now, after scrolling and motion: from what was last presented, or where
/// nothing was, from where they were sent or laid out.
/// </summary>
internal sealed class OnScreen(Nodes nodes)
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

            if (!above.SentTransform.IsIdentity)
            {
                Matrix3x2 moved = TransformMatrix(above.SentTransform, above.Rect);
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
