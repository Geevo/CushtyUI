using System.Numerics;

namespace CushtyUI;

/// <summary>
/// Drag and drop: the element pressed on that may be dragged, the drag in progress, in the app or from another one,
/// and the drop target it's over. What the app reads of it is <see cref="State"/>.
/// </summary>
internal sealed class DragDrop(Nodes nodes, OnScreen onScreen, Popups popups)
{
    /// <summary>How far (logical px) the pointer moves with the button held before a press becomes a drag.</summary>
    public const float Threshold = 4;

    // How far inside a scroller's far edge an axis drag's point is held, past it: the edge itself is outside.
    private const float InsideEdge = 0.5f;

    private int _pressed = -1; // the draggable element pressed on, not yet moved far enough
    private Vector2 _pressedAt;

    // An axis drag: what the source was in when pressed, which it is kept inside, and from the source's leading edge to
    // the press and on to its end.
    private int _parent = -1;
    private float _lead, _trail;

    private int[] _noHit = new int[16];
    private int _noHitCount;

    /// <summary>What the app reads of the drag.</summary>
    public DragState State { get; set; } = new();

    /// <summary>Whether a drag is in progress.</summary>
    public bool IsActive { get; private set; }

    /// <summary>Whether the drag in progress came from another app.</summary>
    public bool IsExternal { get; private set; }

    /// <summary>The drop target the drag is over, or -1.</summary>
    public int Target { get; private set; } = -1;

    /// <summary>The pointer itself, which an axis drag's point may be held short of.</summary>
    public Vector2 Pointer { get; private set; }

    /// <summary>Visual ids of the drag's previews and all in them, which hit tests skip.</summary>
    public ReadOnlySpan<int> NoHitVisualIds => _noHit.AsSpan(0, _noHitCount);

    /// <summary>A press on <paramref name="hit"/>: what's draggable there may be dragged.</summary>
    public void Press(int hit, Vector2 point)
    {
        _pressedAt = point;
        int node = hit;
        while (node >= 0 && !nodes[node].Disabled && !nodes[node].Draggable)
        {
            node = nodes[node].Parent;
        }

        _pressed = node >= 0 && !nodes[node].Disabled ? node : -1;
    }

    /// <summary>
    /// The pointer moved with the button held. True if the move is a drag's: one in progress, or one that it started,
    /// of <paramref name="started"/> (else -1).
    /// </summary>
    public bool MoveTo(Vector2 point, out int started)
    {
        started = -1;
        if (IsActive)
        {
            if (!IsExternal)
            {
                State.Point = Held(point);
            }

            return !IsExternal;
        }

        int source = _pressed;
        if (source < 0)
        {
            return false;
        }

        if (!nodes[source].Alive || nodes[source].Disabled || !nodes[source].Draggable)
        {
            _pressed = -1;
            return false;
        }

        if (Vector2.DistanceSquared(point, _pressedAt) < Threshold * Threshold)
        {
            return false;
        }

        RectF bounds = onScreen.BoundsOf(source);
        Begin(external: false);
        State.Payload = nodes[source].Payload;
        State.Axis = nodes[source].DragAxis;
        bool across = State.Axis == DragAxis.Horizontal;
        _parent = nodes[source].Parent;
        _lead = across ? _pressedAt.X - bounds.X : _pressedAt.Y - bounds.Y;
        _trail = across ? bounds.Right - _pressedAt.X : bounds.Bottom - _pressedAt.Y;
        State.Point = Held(point);
        State.Grab = onScreen.PointIn(source, _pressedAt);
        State.SourceSize = new Vector2(bounds.Width, bounds.Height);
        started = source;
        return true;
    }

    /// <summary>Files or text are dragged in from another app.</summary>
    public void BeginExternal() => Begin(external: true);

    /// <summary>Where a drag from another app is.</summary>
    public void MoveExternalTo(Vector2 point) => State.Point = Pointer = point;

    /// <summary>
    /// Finds the drop target under the drag, from what's under the pointer without the preview, and where in it the
    /// drag is. True if it's another than it was.
    /// </summary>
    public bool Track(int hit)
    {
        int was = Target;
        Target = TargetAbove(hit);
        State.OverTarget = Target >= 0;
        if (Target >= 0)
        {
            RectF bounds = onScreen.BoundsOf(Target);
            State.TargetPoint = onScreen.PointIn(Target, State.Point);
            State.TargetSize = new Vector2(bounds.Width, bounds.Height);
            State.InUpperHalf = State.TargetPoint.Y < bounds.Height / 2;
            State.Slot = IsExternal ? -1 : SlotIn(Target);
        }
        else
        {
            State.TargetPoint = State.TargetSize = default;
            State.InUpperHalf = false;
            State.Slot = -1;
        }

        return Target != was;
    }

    /// <summary>
    /// The button let go: the target takes the drop. False if the drag isn't over one that's on, or brings nothing.
    /// </summary>
    public bool TryDrop()
    {
        if (!IsActive || Target < 0 || !nodes[Target].Alive || nodes[Target].Disabled)
        {
            return false;
        }

        bool isEmpty = IsExternal && State.Files.Count == 0 && State.Text == null;
        if (isEmpty || !TakesDrop(Target))
        {
            return false;
        }

        State.Dropped = true;
        return true;
    }

    /// <summary>Ends the drag, dropped or given up, and forgets what was pressed. False if none was on.</summary>
    public bool End()
    {
        _pressed = -1;
        if (!IsActive)
        {
            return false;
        }

        IsActive = IsExternal = false;
        Target = -1;
        State.Clear();
        return true;
    }

    /// <summary>The element went.</summary>
    public void Forget(int node)
    {
        if (_pressed == node)
        {
            _pressed = -1;
        }

        if (Target == node)
        {
            Target = -1;
        }
    }

    /// <summary>After an update: finds the drag's previews, which hit tests skip with all in them.</summary>
    public void FindPreviews()
    {
        _noHitCount = 0;
        foreach (int popup in popups.Open)
        {
            if (nodes[popup].Alive && nodes[popup].Follow)
            {
                SkipInHitTests(popup);
            }
        }
    }

    private void Begin(bool external)
    {
        State.Clear();
        State.Active = IsActive = true;
        State.External = IsExternal = external;
        _pressed = Target = -1;
    }

    private bool TakesDrop(int node) => IsExternal ? nodes[node].HasFileDrop : nodes[node].HasDrop;

    private int TargetAbove(int hit)
    {
        int modal = popups.TopModal;
        for (int node = hit; node >= 0; node = nodes[node].Parent)
        {
            // While a dialog is open only what's in it takes a drop, and its scrim (which takes the dialog's files),
            // though it's made inside a drop zone of the page.
            bool outside = modal >= 0 && !nodes.IsInside(node, modal);
            if (nodes[node].Disabled || (outside && !IsScrimOf(node, modal)))
            {
                return -1;
            }

            if (TakesDrop(node))
            {
                return node;
            }

            if (outside)
            {
                return -1;
            }
        }

        return -1;
    }

    // Whether the element is the scrim made just before this dialog, over the window behind it.
    private bool IsScrimOf(int node, int modal) =>
        nodes[node].Scrim && nodes[node].Parent == nodes[modal].Parent && nodes[node].NextSibling == modal;

    // DragState.Slot: the target's Draggable children laid out without the gap (those after it moved back by its
    // size and the target's gap), and the first whose halfway point, gap included, is past the dragged item's
    // leading edge. That puts the gap where the item's edge is nearest, and the gap moving doesn't move it.
    private int SlotIn(int target)
    {
        RectF bounds = nodes[target].Rect;
        bool row = nodes[target].Layout.Direction == Axis.Row;
        bool fromRight = row && nodes[target].Mirrors;
        // Where the item is among the children, which are scrolled under the target's edges.
        Vector2 at = State.TargetPoint - State.Grab + onScreen.ScrollOf(target);
        float lead = at.Y;
        if (row)
        {
            lead = fromRight ? bounds.Width - at.X - State.SourceSize.X : at.X;
        }

        float spacing = nodes[target].Layout.Gap;
        float shift = 0;
        int slot = 0;
        for (int child = nodes[target].FirstChild; child >= 0; child = nodes[child].NextSibling)
        {
            ref Node childNode = ref nodes[child];
            if (!childNode.Alive)
            {
                continue;
            }

            float size = row ? childNode.Rect.Width : childNode.Rect.Height;
            if (childNode.DropGap)
            {
                shift += size + spacing;
                continue;
            }

            if (!childNode.Draggable)
            {
                continue;
            }

            RectF kid = childNode.Rect;
            float start = kid.Y - bounds.Y;
            if (row)
            {
                start = fromRight ? bounds.Right - kid.Right : kid.X - bounds.X;
            }

            start -= shift;
            if (lead < start + ((size + spacing) / 2))
            {
                break;
            }

            slot++;
        }

        return slot;
    }

    // The pointer as the drag sees it. An axis drag is held to the line through the press, and the source kept inside
    // its parent, where the parent is now: a page scrolled under the drag moves the bounds with it. A parent that
    // runs on past a scroller's edge (the rows of a list scrolled part way) stops at that edge, which the pointer
    // may reach, to scroll the list on.
    private Vector2 Held(Vector2 point)
    {
        Pointer = point;
        if (State.Axis == DragAxis.Both)
        {
            return point;
        }

        bool across = State.Axis == DragAxis.Horizontal;
        float along = across ? _pressedAt.X : _pressedAt.Y;
        // The source itself leaves its parent while it's dragged (the rows close up), so the parent is the one it
        // was pressed in.
        if (_parent >= 0 && nodes[_parent].Alive)
        {
            (float least, float most) = ReachIn(_parent, across);
            along = Math.Clamp(across ? point.X : point.Y, least, most);
        }

        return across ? new Vector2(along, _pressedAt.Y) : new Vector2(_pressedAt.X, along);
    }

    // How far along its axis the pointer may go with the source still in its parent, and in what scrolls that.
    private (float Least, float Most) ReachIn(int parent, bool across)
    {
        (float first, float last) = SpanOf(parent, across);
        float least = first + _lead;
        float most = MathF.Max(least, last - _trail);
        ScrollMode scrolls = across ? ScrollMode.Horizontal : ScrollMode.Vertical;
        int scroller = parent;
        while (scroller >= 0 && (nodes[scroller].Layout.Scroll & scrolls) == 0)
        {
            scroller = nodes[scroller].Parent;
        }

        if (scroller < 0)
        {
            return (least, most);
        }

        // Held just inside the far edge, which belongs to what's after the scroller: there the drag would be over the
        // page and stop scrolling the list.
        (float edge, float end) = SpanOf(scroller, across);
        least = MathF.Max(least, edge);
        return (least, MathF.Max(least, MathF.Min(most, end - InsideEdge)));
    }

    // Where a node is now on one axis: its leading and trailing edges.
    private (float First, float Last) SpanOf(int node, bool across)
    {
        RectF bounds = onScreen.BoundsOf(node);
        return across ? (bounds.X, bounds.Right) : (bounds.Y, bounds.Bottom);
    }

    private void SkipInHitTests(int node)
    {
        if (_noHitCount == _noHit.Length)
        {
            Array.Resize(ref _noHit, _noHitCount * 2);
        }

        _noHit[_noHitCount++] = node + 1;
        for (int child = nodes[node].FirstChild; child >= 0; child = nodes[child].NextSibling)
        {
            SkipInHitTests(child);
        }
    }
}
