using System.Numerics;
using GpuCs.Compositing;

namespace GpuCs.UI;

// Drag and drop: a Draggable element moved inside the window onto an OnDrop target, or files and text
// dragged in from another app onto an OnFileDrop target. The tree finds sources and targets and keeps
// Ui.Drag current; the host routes pointer and drop events here and re-renders when told to.
public sealed partial class ElementTree<TMsg>
{
    /// <summary>How far (logical px) the pointer must move with the button held before a press becomes a drag.</summary>
    public const float DragThreshold = 4;

    /// <summary>Autoscroll speed (logical px per second) with the pointer at, or past, a scroll container's edge.</summary>
    public const float AutoScrollSpeed = 900;

    private int _dragCandidate = -1;   // Draggable node pressed on, not yet moved far enough
    private Vector2 _dragStart;
    private int _dragParent = -1;      // an axis drag: what the source was in when pressed, which it is kept inside
    private Vector2 _dragLine;         // an axis drag: the press, whose line the pointer is held to
    private float _dragLead, _dragTrail; // an axis drag: from the source's leading edge to the press, and on to its end
    private bool _dragging, _external;
    private int _dragTarget = -1;
    private int _autoScroll = -1;      // vertical scroll container the drag was last over
    private int[] _noHit = new int[16];
    private int _noHitCount;

    /// <summary>A drag is in progress (in-app or from another app).</summary>
    public bool DragActive => _dragging;

    /// <summary>The drag in progress came from another app.</summary>
    public bool DragExternal => _dragging && _external;

    /// <summary>Visual ids of drag previews and everything in them: hit tests skip them.</summary>
    public ReadOnlySpan<int> NoHitVisualIds => _noHit.AsSpan(0, _noHitCount);

    /// <summary>Visual id of the drop target under the drag, or -1.</summary>
    public int DragTargetVisualId => _dragging && _dragTarget >= 0 ? _dragTarget + 1 : -1;

    private DragState DragInfo => (_ui ?? throw new InvalidOperationException("Attach a Ui first.")).Drag;

    /// <summary>A left press at (x, y) on <paramref name="hitVisualId"/>: remembers the drag source under it, if any.</summary>
    public void DragPress(int hitVisualId, float x, float y)
    {
        _dragCandidate = -1;
        _dragStart = new Vector2(x, y);
        for (int n = NodeOf(hitVisualId); n >= 0; n = _nodes[n].Parent)
        {
            if (_nodes[n].Disabled) return;
            if (!_nodes[n].Draggable) continue;
            _dragCandidate = n;
            return;
        }
    }

    /// <summary>
    /// The pointer moved to (x, y) with the left button held. True if the move belongs to a drag: one already
    /// running, or one this move started (the press on the source is then cancelled, so no click follows).
    /// </summary>
    public bool DragMove(float x, float y)
    {
        if (_dragging)
        {
            if (_external) return false;
            DragInfo.Point = Held(x, y);
            return true;
        }
        int c = _dragCandidate;
        if (c < 0) return false;
        if (!_nodes[c].Alive || _nodes[c].Disabled || !_nodes[c].Draggable)
        {
            _dragCandidate = -1;
            return false;
        }
        if (Vector2.DistanceSquared(new Vector2(x, y), _dragStart) < DragThreshold * DragThreshold) return false;

        _dragCandidate = -1;
        if (_pressed >= 0)
        {
            int p = _pressed;
            _pressed = -1;
            SyncPaint(p, interaction: true);
        }
        RectF r = _nodes[c].Rect;
        if (Snapshot != null && Snapshot.TryGetBounds(c + 1, out RectF presented)) r = presented;
        DragState d = DragInfo;
        d.Clear();
        d.Active = true;
        d.Payload = _nodes[c].Payload;
        d.Axis = _nodes[c].DragAxis;
        Vector2 start = _dragStart;
        _dragParent = _nodes[c].Parent;
        _dragLine = start;
        bool across = d.Axis == DragAxis.Horizontal;
        _dragLead = across ? start.X - r.X : start.Y - r.Y;
        _dragTrail = across ? r.Right - start.X : r.Bottom - start.Y;
        d.Point = Held(x, y);
        if (Snapshot != null && Snapshot.TryMapToLocal(c + 1, start.X, start.Y, out Vector2 local)) start = local;
        d.Grab = new Vector2(start.X - r.X, start.Y - r.Y);
        d.SourceSize = new Vector2(r.Width, r.Height);
        _dragging = true;
        _external = false;
        _dragTarget = -1;
        _autoScroll = -1;
        _semanticChanges++;
        return true;
    }

    // DragState.Slot: the target's Draggable children laid out without the gap (those after it moved back by its
    // size and the target's gap), and the first whose halfway point, gap included, is past the dragged item's
    // leading edge. That puts the gap where the item's edge is nearest, and the gap moving doesn't move it.
    private int SlotIn(int target, DragState d)
    {
        bool row = _nodes[target].Layout.Direction == Axis.Row;
        float lead = row ? d.TargetPoint.X - d.Grab.X : d.TargetPoint.Y - d.Grab.Y;
        float origin = row ? _nodes[target].Rect.X : _nodes[target].Rect.Y, spacing = _nodes[target].Layout.Gap, shift = 0;
        int slot = 0;
        for (int c = _nodes[target].FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            ref Node n = ref _nodes[c];
            if (!n.Alive) continue;
            float size = row ? n.Rect.Width : n.Rect.Height;
            if (n.DropGap)
            {
                shift += size + spacing;
                continue;
            }
            if (!n.Draggable) continue;
            float start = (row ? n.Rect.X : n.Rect.Y) - origin - shift;
            if (lead < start + (size + spacing) / 2) break;
            slot++;
        }
        return slot;
    }

    // The pointer as the drag sees it. An axis drag is held to the line through the press, and the source kept inside
    // its parent, where the parent is now: a page scrolled under the drag moves the bounds with it. A parent that
    // runs on past a scroller's edge (the rows of a list scrolled part way) stops at that edge, which the pointer
    // may reach, to scroll the list on.
    private Vector2 Held(float x, float y)
    {
        DragAxis axis = DragInfo.Axis;
        if (axis == DragAxis.Both)
        {
            return new Vector2(x, y);
        }

        bool across = axis == DragAxis.Horizontal;
        float along = across ? x : y;
        // The source itself leaves its parent while it's dragged (the rows close up), so the parent is the one it
        // was pressed in.
        int parent = _dragParent >= 0 && _nodes[_dragParent].Alive ? _dragParent : -1;
        if (parent >= 0)
        {
            (float first, float last) = SpanOf(parent, across);
            float least = first + _dragLead;
            float most = MathF.Max(least, last - _dragTrail);
            ScrollMode scrolls = across ? ScrollMode.Horizontal : ScrollMode.Vertical;
            for (int n = parent; n >= 0; n = _nodes[n].Parent)
            {
                if ((_nodes[n].Layout.Scroll & scrolls) == 0)
                {
                    continue;
                }

                (float edge, float end) = SpanOf(n, across);
                least = MathF.Max(least, edge);
                most = MathF.Max(least, MathF.Min(most, end));
                break;
            }

            along = Math.Clamp(along, least, most);
        }
        else
        {
            along = across ? _dragLine.X : _dragLine.Y;
        }

        return across ? new Vector2(along, _dragLine.Y) : new Vector2(_dragLine.X, along);
    }

    // Where a node is now on one axis, as presented: its leading and trailing edges.
    private (float First, float Last) SpanOf(int node, bool across)
    {
        RectF bounds = _nodes[node].Rect;
        if (Snapshot != null && Snapshot.TryGetBounds(node + 1, out RectF presented))
        {
            bounds = presented;
        }

        return across ? (bounds.X, bounds.Right) : (bounds.Y, bounds.Bottom);
    }

    /// <summary>Files or text are being dragged in from another app (the first drop event of a drag).</summary>
    public void ExternalDragBegin()
    {
        if (_dragging && _external) return;
        if (_dragging) DragEnd();
        DragState d = DragInfo;
        d.Clear();
        d.Active = true;
        d.External = true;
        _dragging = _external = true;
        _dragTarget = -1;
        _autoScroll = -1;
        _dragCandidate = -1;
    }

    /// <summary>Where an external drag is (window logical px).</summary>
    public void ExternalDragMove(float x, float y)
    {
        if (DragExternal) DragInfo.Point = new Vector2(x, y);
    }

    /// <summary>A file path delivered by an external drop.</summary>
    public void ExternalDropFile(string path)
    {
        if (DragExternal) DragInfo.FileList.Add(path);
    }

    /// <summary>Text delivered by an external drop (appended if there is more than one piece).</summary>
    public void ExternalDropText(string text)
    {
        if (DragExternal) DragInfo.Text = DragInfo.Text == null ? text : DragInfo.Text + text;
    }

    /// <summary>
    /// After the drag moved (or content scrolled under it): the drop target now under the pointer
    /// (<paramref name="hitVisualId"/>, hit-tested without the preview), where in it the pointer is, and
    /// the hover. Returns true: the app should describe the window again for the new position.
    /// </summary>
    public bool DragTrack(int hitVisualId)
    {
        if (!_dragging) return false;
        DragState d = DragInfo;
        int target = -1;
        for (int n = NodeOf(hitVisualId); n >= 0; n = _nodes[n].Parent)
        {
            if (_nodes[n].Disabled) break;
            if (_external ? _nodes[n].HasFileDrop : _nodes[n].HasDrop)
            {
                target = n;
                break;
            }
        }
        for (int n = NodeOf(hitVisualId); n >= 0; n = _nodes[n].Parent)
            if ((_nodes[n].Layout.Scroll & ScrollMode.Vertical) != 0)
            {
                _autoScroll = n;
                break;
            }
        if (target != _dragTarget) _semanticChanges++;
        _dragTarget = target;
        if (_hovered != target)
        {
            int old = _hovered;
            _hovered = target;
            if (old >= 0) SyncPaint(old, interaction: true);
            if (target >= 0) SyncPaint(target, interaction: true);
        }
        _tooltipOwner = -1;
        d.OverTarget = target >= 0;
        if (target >= 0)
        {
            RectF r = _nodes[target].Rect;
            if (Snapshot != null && Snapshot.TryGetBounds(target + 1, out RectF presented)) r = presented;
            Vector2 point = d.Point;
            if (Snapshot != null && Snapshot.TryMapToLocal(target + 1, point.X, point.Y, out Vector2 local)) point = local;
            d.TargetPoint = new Vector2(point.X - r.X, point.Y - r.Y);
            d.TargetSize = new Vector2(r.Width, r.Height);
            d.Slot = _external ? -1 : SlotIn(target, d);
            _ui!.DragTarget = _external ? _fileDrops[target] : _drops[target];
            _ui.HasDragTarget = true;
        }
        else
        {
            d.TargetPoint = d.TargetSize = default;
            d.Slot = -1;
            _ui!.HasDragTarget = false;
        }
        return true;
    }

    /// <summary>
    /// The drag was released (or the external drop completed) after <see cref="DragTrack"/>: the target's message,
    /// with <see cref="DragState.Dropped"/> set for <c>Update</c>. False if it isn't over an enabled target, or an
    /// external drop brought nothing. Call <see cref="DragEnd"/> after delivering it.
    /// </summary>
    public bool TryDrop(out TMsg message)
    {
        message = default;
        int t = _dragTarget;
        if (!_dragging || t < 0 || !_nodes[t].Alive || _nodes[t].Disabled) return false;
        if (_external && DragInfo.Files.Count == 0 && DragInfo.Text == null) return false;
        if (_external ? !_nodes[t].HasFileDrop : !_nodes[t].HasDrop) return false;
        message = _external ? _fileDrops[t] : _drops[t];
        DragInfo.Dropped = true;
        return true;
    }

    /// <summary>Ends the drag (dropped or cancelled) and clears <see cref="Ui{TMsg}.Drag"/>. True if one was running.</summary>
    public bool DragEnd()
    {
        _dragCandidate = -1;
        if (!_dragging) return false;
        _dragging = _external = false;
        _dragTarget = -1;
        _autoScroll = -1;
        if (_hovered >= 0)
        {
            int old = _hovered;
            _hovered = -1;
            SyncPaint(old, interaction: true);
        }
        DragInfo.Clear();
        _ui!.HasDragTarget = false;
        _semanticChanges++;
        return true;
    }

    /// <summary>
    /// While dragging near (or past) the top or bottom edge of the scroll container the drag is over, scrolls it by
    /// one step of <paramref name="dt"/> seconds, faster closer to the edge. False when the pointer is away from the
    /// edges or the container can't move that way: nothing to repeat.
    /// </summary>
    public bool DragAutoScroll(float dt, double now)
    {
        int n = _autoScroll;
        if (!_dragging || n < 0 || !_nodes[n].Alive || Snapshot == null || !Snapshot.TryGetBounds(n + 1, out RectF b)) return false;
        Vector2 p = DragInfo.Point;
        Snapshot.TryMapToLocal(n + 1, p.X, p.Y, out p);
        if (p.X < b.X || p.X > b.Right) return false;
        float zone = MathF.Min(32, b.Height / 4);
        float depth = p.Y < b.Y + zone ? -(b.Y + zone - p.Y) / zone : p.Y > b.Bottom - zone ? (p.Y - (b.Bottom - zone)) / zone : 0;
        if (depth == 0) return false;
        depth = Math.Clamp(depth, -1, 1);
        Snapshot.TryGetScrollOffset(n + 1, out Vector2 offset);
        float max = _nodes[n].HasSentExtent ? _nodes[n].SentExtent.Y - _nodes[n].Rect.Height : 0;
        if (depth < 0 ? offset.Y <= 0.5f : offset.Y >= max - 0.5f) return false;
        _now = now;
        // Only this container moves: at its end the rest of a step doesn't go on to the page around it.
        Send(CompositorCommand.ScrollWithin(n + 1, 0, depth * AutoScrollSpeed * dt, now));
        return true;
    }

    // Drag previews (and their content) are left out of hit tests. Few nodes: collected after each update.
    private void CollectNoHit()
    {
        _noHitCount = 0;
        for (int i = 0; i < _overlayCount; i++)
        {
            int o = _overlays[i];
            if (_nodes[o].Alive && _nodes[o].Follow) AddNoHit(o);
        }
    }

    private void AddNoHit(int n)
    {
        if (_noHitCount == _noHit.Length) Array.Resize(ref _noHit, _noHitCount * 2);
        _noHit[_noHitCount++] = n + 1;
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling) AddNoHit(c);
    }
}
