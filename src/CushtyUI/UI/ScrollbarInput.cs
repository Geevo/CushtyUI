using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Motion;

namespace CushtyUI;

/// <summary>
/// The pointer on the scrollbars: which bar it's over, the thumb it holds and drags, and a press on a track, which
/// pages. Where a bar is drawn is <see cref="Scrollbars"/>.
/// </summary>
/// <param name="nodes">The elements.</param>
/// <param name="sender">Where the scrolling goes.</param>
/// <param name="popups">A thumb under a dialog opened while it's held lets go.</param>
/// <param name="anchorRows">Told of a list whose rows have their own heights as the thumb moves it.</param>
internal sealed class ScrollbarInput(Nodes nodes, Sender sender, Popups popups, Action<int> anchorRows)
{
    /// <summary>Extra reach outside the bar, so a 6 px thumb is not a 6 px target.</summary>
    public const float HitSlop = 4;

    /// <summary>How the thumb widens and lights with the pointer over its bar, when the theme asks it to.</summary>
    public static readonly SpringSpec HoverSpring = new(0.18, 0);

    private int _axis;   // the held thumb's: 0 across, 1 down
    private float _grab; // the pointer less the thumb's leading edge when it was taken
    private RectF _rect; // the scroller's presented rect then
    private Matrix3x2 _toLocal = Matrix3x2.Identity; // and the window to its own space, its transforms undone

    // Where the drag has come to and where it was last sent, in the document: a list laid out from an origin takes its
    // own offset from them.
    private double _offset, _sentOffset;
    private bool _isPending;

    private struct Bar
    {
        public int Node;
        public int Axis;
        public RectF Rect;
        public Vector2 Extent;
        public Vector2 At;
        public Vector2 Offset;
        public Matrix3x2 ToLocal;
    }

    /// <summary>The scroller whose thumb is held, or -1.</summary>
    public int Held { get; private set; } = -1;

    /// <summary>The scroller whose bar shows the pointer over it, or -1.</summary>
    public int Hovered { get; private set; } = -1;

    /// <summary>Whether the held thumb has moved since it was last sent.</summary>
    public bool IsPending => _isPending && Held >= 0;

    /// <summary>What a scroller's bars stand for: what's in it, or the whole document of a list laid out in part.
    /// </summary>
    public static Vector2 ExtentOf(ref Node node) =>
        node.SentDocExtent > 0 ? new Vector2(node.SentExtent.X, (float)node.SentDocExtent) : node.SentExtent;

    /// <summary>Whether a window point over <paramref name="hit"/> is on a bar, or a thumb is held.</summary>
    public bool IsOver(int hit, Vector2 point, PresentationSnapshot snapshot, Theme theme) =>
        Held >= 0 || FindBar(hit, point, snapshot, theme, out _);

    /// <summary>
    /// A press at a window point over <paramref name="hit"/>: on a thumb it holds it, on a track it pages towards the
    /// pointer. False if it's on neither.
    /// </summary>
    public bool Press(int hit, Vector2 point, PresentationSnapshot snapshot, Theme theme)
    {
        if (!FindBar(hit, point, snapshot, theme, out Bar bar))
        {
            return false;
        }

        bool down = bar.Axis == 1;
        ref Node node = ref nodes[bar.Node];
        double scrolled = down ? node.VOrigin + bar.Offset.Y : bar.Offset.X;
        Scrollbars.Thumb(bar.Rect, bar.Extent, node.Layout.Scrollbar, bar.Axis, scrolled, out RectF thumb);
        float pointer = down ? bar.At.Y : bar.At.X;
        float start = down ? thumb.Y : thumb.X;
        float length = down ? thumb.Height : thumb.Width;
        if (pointer < start || pointer >= start + length)
        {
            float page = (down ? bar.Rect.Height : bar.Rect.Width) * Scrollers.PageFraction;
            Scroll(bar.Node, bar.Axis, pointer < start ? -page : page, ScrollToMode.AnimateBy);
            return true;
        }

        Held = bar.Node;
        _axis = bar.Axis;
        _grab = pointer - start;
        _rect = bar.Rect;
        _toLocal = bar.ToLocal;
        _sentOffset = scrolled;
        _isPending = false;
        Scroll(Held, _axis, float.NaN, ScrollToMode.Snap, dragging: true);
        return true;
    }

    /// <summary>
    /// The pointer moved with a thumb held: where its scroller should scroll to, which <see cref="Flush"/> sends.
    /// Several moves can come in a frame, and are sent once with the rows for where it came to. False with none held.
    /// </summary>
    public bool DragTo(Vector2 point)
    {
        if (Held < 0)
        {
            return false;
        }

        ref Node node = ref nodes[Held];
        if (!node.Alive || node.Disabled || node.Inert || popups.IsUnderModal(Held))
        {
            // Gone, turned off or under a modal opened while held: it takes no more of the drag, as it would take no
            // press.
            LetGo();
            return false;
        }

        var at = Vector2.Transform(point, _toLocal);
        float pointer = (_axis == 1 ? at.Y : at.X) - _grab;
        double offset = Scrollbars.OffsetForThumb(_rect, ExtentOf(ref node), node.Layout.Scrollbar, _axis, pointer);
        if (offset == _sentOffset)
        {
            return true;
        }

        _offset = offset;
        _isPending = true;

        // This sets the offset, so it's known before the compositor presents it. A virtualised list takes it at once:
        // if the drag crossed a page, VirtualWindowsStale turns true and the caller renders the new rows before
        // flushing, so the rows and the scroll land in one batch. Waiting for the presented offset would show the jump
        // a frame or more before the rows.
        if (_axis == 1 && node.Virtual)
        {
            node.ScrollY = (float)(offset - node.VOrigin);
            if (node.VRows != null)
            {
                // Rows of their own heights are laid out around the row at the top: the row there now, which may be
                // out of the part laid out, or past the rows realised, is where the next layout puts them.
                anchorRows(Held);
            }
        }

        return true;
    }

    /// <summary>Sends where the held thumb has come to, if it moved since it was last sent.</summary>
    public void Flush()
    {
        if (!IsPending)
        {
            return;
        }

        _isPending = false;
        _sentOffset = _offset;
        // From the list's origin as it is now, which the rows sent with this may have just moved.
        double offset = _axis == 1 ? _offset - nodes[Held].VOrigin : _offset;
        Scroll(Held, _axis, (float)offset, ScrollToMode.Snap, dragging: true);
    }

    /// <summary>Lets go of the thumb where it has come to. False if none was held.</summary>
    public bool Release()
    {
        if (Held < 0)
        {
            return false;
        }

        Flush();
        LetGo();
        return true;
    }

    /// <summary>
    /// The pointer is at a window point over <paramref name="hit"/>, none held: lights and widens the bar it's over and
    /// lets go of the one it left, where the theme says how. A held thumb stays lit.
    /// </summary>
    public void HoverAt(int hit, Vector2 point, PresentationSnapshot snapshot, Theme theme)
    {
        bool shows = theme.ScrollbarHoverThickness > 0 || theme.ScrollbarHover.A > 0;
        if (shows && Held < 0)
        {
            Hover(FindBar(hit, point, snapshot, theme, out Bar bar) ? bar.Node : -1, theme);
        }
    }

    /// <summary>The pointer left the window: the bar it was over goes back to rest.</summary>
    public void Leave(Theme theme)
    {
        if (Held < 0)
        {
            Hover(-1, theme);
        }
    }

    /// <summary>The element went: a pane made after in its slot isn't the one held.</summary>
    public void Forget(int node)
    {
        if (Held == node)
        {
            Held = -1;
            _isPending = false;
        }
    }

    // The thumb goes, its scroller (if still there) left at the offset last sent.
    private void LetGo()
    {
        int node = Held;
        Held = -1;
        _isPending = false;
        if (nodes[node].Alive)
        {
            Scroll(node, _axis, float.NaN, ScrollToMode.Snap);
        }
    }

    private void Scroll(int node, int axis, float to, ScrollToMode mode, bool dragging = false)
    {
        float x = axis == 0 ? to : float.NaN;
        float y = axis == 1 ? to : float.NaN;
        sender.Send(CompositorCommand.ScrollTo(node + 1, x, y, mode, sender.Now, dragging: dragging));
    }

    private void Hover(int node, Theme theme)
    {
        if (node == Hovered)
        {
            return;
        }

        if (Hovered >= 0 && Hovered < nodes.Capacity)
        {
            Light(Hovered, 0, theme);
        }

        Hovered = node;
        if (node >= 0)
        {
            Light(node, 1, theme);
        }
    }

    private void Light(int node, float lit, Theme theme)
    {
        var to = new Vector4(lit, theme.ScrollbarHoverThickness, 0, 0);
        sender.Send(CompositorCommand.Animate(node + 1, VisualProperty.ScrollbarHover, to, HoverSpring, sender.Now));
    }

    // The bar under a window point: the innermost scroller showing one there, in its own coordinates. A bar takes the
    // pointer HitSlop either side of it, and as far in as the theme widens it on hover.
    private bool FindBar(int hit, Vector2 point, PresentationSnapshot snapshot, Theme theme, out Bar bar)
    {
        bar = default;
        for (int index = hit; index >= 0; index = nodes[index].Parent)
        {
            ref Node node = ref nodes[index];
            bool takesInput = !node.Disabled && !node.Inert;
            bool scrolls = node.Layout.Scroll != ScrollMode.None && node.HasSentExtent;
            if (node.Layout.Scrollbar <= 0
                || !scrolls
                || !takesInput
                || !snapshot.TryGetBounds(index + 1, out RectF rect))
            {
                continue;
            }

            snapshot.TryGetScrollOffset(index + 1, out Vector2 offset);
            snapshot.TryGetToLocal(index + 1, out Matrix3x2 toLocal);
            Vector2 extent = ExtentOf(ref node);
            // Each scroller converts the window point itself, through every transform above it.
            var at = Vector2.Transform(point, toLocal);
            // Widened on hover, the bar reaches further into the content, and so does where it takes the pointer.
            float reach = HitSlop + MathF.Max(0, theme.ScrollbarHoverThickness - node.Layout.Scrollbar);
            bool bars = false;
            for (int axis = 1; axis >= 0; axis--)
            {
                if (!Scrollbars.Track(rect, extent, node.Layout.Scrollbar, axis, out RectF track))
                {
                    continue;
                }

                bars = true;
                RectF taken = axis == 1
                    ? new RectF(track.X - reach, track.Y, track.Width + reach + HitSlop, track.Height)
                    : new RectF(track.X, track.Y - reach, track.Width, track.Height + reach + HitSlop);
                if (!taken.Contains(at.X, at.Y))
                {
                    continue;
                }

                bar = new Bar
                {
                    Node = index,
                    Axis = axis,
                    Rect = rect,
                    Extent = extent,
                    At = at,
                    Offset = offset,
                    ToLocal = toLocal,
                };
                return true;
            }

            // The innermost container showing a bar owns the press; one with nothing to scroll shows none, and an
            // outer list's bar over it still takes the press.
            if (bars)
            {
                return false;
            }
        }

        return false;
    }
}
