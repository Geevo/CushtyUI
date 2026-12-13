using System.Numerics;
using GpuCs.Compositing;

namespace GpuCs.UI;

// Drag and drop: a Draggable element moved inside the window onto an OnDrop target, or files and text
// dragged in from another app onto an OnFileDrop target. The tree finds sources and targets and keeps
// Ui.Drag current; the host routes pointer and drop events here and re-renders when told to.
public sealed partial class ElementTree<TMsg>
{
    /// <summary>
    /// How far (logical px) the pointer must move with the button held before a press becomes a drag.
    /// </summary>
    public const float DragThreshold = 4;

    /// <summary>
    /// Autoscroll speed (logical px per second) with the pointer at, or past, a scroll container's edge.
    /// </summary>
    public const float AutoScrollSpeed = 900;

    /// <summary>
    /// How far past a scroll container's edge (logical px) the pointer goes for each step up in autoscroll speed: one
    /// more <see cref="AutoScrollSpeed"/> each, to four times it.
    /// </summary>
    public const float AutoScrollRamp = 40;

    // How far inside a scroller's far edge an axis drag's point is held, past it: the edge itself is outside.
    private const float InsideEdge = 0.5f;

    private int _dragCandidate = -1;   // Draggable node pressed on, not yet moved far enough
    private Vector2 _dragStart;
    private int _dragParent = -1;      // an axis drag: what the source was in when pressed, which it is kept inside
    private Vector2 _dragLine;         // an axis drag: the press, whose line the pointer is held to
    private float _dragLead, _dragTrail; // an axis drag: from the source's leading edge to the press, and on to its end
    private Vector2 _dragPointer;      // the pointer itself, which an axis drag's point may be held short of
    private bool _external;
    private int _dragTarget = -1;
    private int _dropCaret = -1;       // the text field showing where a drop lands, with the window's caret
    private int _autoScroll = -1;      // vertical scroll container the drag was last over
    private int[] _noHit = new int[16];
    private int _noHitCount;

    /// <summary>A drag is in progress (in-app or from another app).</summary>
    public bool DragActive { get; private set; }

    /// <summary>The drag in progress came from another app.</summary>
    public bool DragExternal => DragActive && _external;

    /// <summary>Visual ids of drag previews and everything in them: hit tests skip them.</summary>
    public ReadOnlySpan<int> NoHitVisualIds => _noHit.AsSpan(0, _noHitCount);

    /// <summary>Visual id of the drop target under the drag, or -1.</summary>
    public int DragTargetVisualId => DragActive && _dragTarget >= 0 ? _dragTarget + 1 : -1;

    private DragState DragInfo => (_ui ?? throw new InvalidOperationException("Attach a Ui first.")).Drag;

    /// <summary>
    /// A left press at (x, y) on <paramref name="hitVisualId"/>: remembers the drag source under it, if any.
    /// </summary>
    public void DragPress(int hitVisualId, float x, float y)
    {
        _dragCandidate = -1;
        _dragStart = new Vector2(x, y);
        for (int node = NodeOf(hitVisualId); node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].Disabled)
            {
                return;
            }

            if (!_nodes[node].Draggable)
            {
                continue;
            }

            _dragCandidate = node;
            return;
        }
    }

    /// <summary>
    /// The pointer moved to (x, y) with the left button held. True if the move belongs to a drag: one already
    /// running, or one this move started (the press on the source is then cancelled, so no click follows).
    /// </summary>
    public bool DragMove(float x, float y)
    {
        if (DragActive)
        {
            if (_external)
            {
                return false;
            }

            DragInfo.Point = Held(x, y);
            return true;
        }

        int candidate = _dragCandidate;
        if (candidate < 0)
        {
            return false;
        }

        if (!_nodes[candidate].Alive || _nodes[candidate].Disabled || !_nodes[candidate].Draggable)
        {
            _dragCandidate = -1;
            return false;
        }

        if (Vector2.DistanceSquared(new Vector2(x, y), _dragStart) < DragThreshold * DragThreshold)
        {
            return false;
        }

        _dragCandidate = -1;
        if (_pressed >= 0)
        {
            int pressed = _pressed;
            _pressed = -1;
            SyncPaint(pressed, interaction: true);
        }

        RectF bounds = _nodes[candidate].Rect;
        if (Snapshot != null && Snapshot.TryGetBounds(candidate + 1, out RectF presented))
        {
            bounds = presented;
        }

        DragState drag = DragInfo;
        drag.Clear();
        drag.Active = true;
        drag.Payload = _nodes[candidate].Payload;
        drag.Axis = _nodes[candidate].DragAxis;
        Vector2 start = _dragStart;
        _dragParent = _nodes[candidate].Parent;
        _dragLine = start;
        bool across = drag.Axis == DragAxis.Horizontal;
        _dragLead = across ? start.X - bounds.X : start.Y - bounds.Y;
        _dragTrail = across ? bounds.Right - start.X : bounds.Bottom - start.Y;
        drag.Point = Held(x, y);
        if (Snapshot != null && Snapshot.TryMapToLocal(candidate + 1, start.X, start.Y, out Vector2 local))
        {
            start = local;
        }

        drag.Grab = new Vector2(start.X - bounds.X, start.Y - bounds.Y);
        drag.SourceSize = new Vector2(bounds.Width, bounds.Height);
        DragActive = true;
        _external = false;
        _dragTarget = -1;
        if (_nodes[candidate].Part == ControlPart.Header && _controls[candidate] is TableState table)
        {
            // A table's title: the table shows its column landing where the title is dragged.
            _movingTable = table;
            table.MovingColumn = _nodes[candidate].OptionIndex;
        }

        _autoScroll = -1;
        _semanticChanges++;
        return true;
    }

    // DragState.Slot: the target's Draggable children laid out without the gap (those after it moved back by its
    // size and the target's gap), and the first whose halfway point, gap included, is past the dragged item's
    // leading edge. That puts the gap where the item's edge is nearest, and the gap moving doesn't move it.
    private int SlotIn(int target, DragState drag)
    {
        bool row = _nodes[target].Layout.Direction == Axis.Row;
        float lead = row ? drag.TargetPoint.X - drag.Grab.X : drag.TargetPoint.Y - drag.Grab.Y;
        float origin = row ? _nodes[target].Rect.X : _nodes[target].Rect.Y;
        float spacing = _nodes[target].Layout.Gap;
        float shift = 0;
        int slot = 0;
        for (int child = _nodes[target].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            ref Node childNode = ref _nodes[child];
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

            float start = (row ? childNode.Rect.X : childNode.Rect.Y) - origin - shift;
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
    private Vector2 Held(float x, float y)
    {
        _dragPointer = new Vector2(x, y);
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
            for (int node = parent; node >= 0; node = _nodes[node].Parent)
            {
                if ((_nodes[node].Layout.Scroll & scrolls) == 0)
                {
                    continue;
                }

                // Held just inside the far edge, which belongs to what's after the scroller: there the drag would
                // be over the page and stop scrolling the list.
                (float edge, float end) = SpanOf(node, across);
                least = MathF.Max(least, edge);
                most = MathF.Max(least, MathF.Min(most, end - InsideEdge));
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
        if (DragActive && _external)
        {
            return;
        }

        if (DragActive)
        {
            DragEnd();
        }

        DragState drag = DragInfo;
        drag.Clear();
        drag.Active = true;
        drag.External = true;
        DragActive = _external = true;
        _dragTarget = -1;
        _autoScroll = -1;
        _dragCandidate = -1;
    }

    /// <summary>Where an external drag is (window logical px).</summary>
    public void ExternalDragMove(float x, float y)
    {
        if (DragExternal)
        {
            DragInfo.Point = _dragPointer = new Vector2(x, y);
        }
    }

    /// <summary>A file path delivered by an external drop.</summary>
    public void ExternalDropFile(string path)
    {
        if (DragExternal)
        {
            DragInfo.FileList.Add(path);
        }
    }

    /// <summary>Text delivered by an external drop (appended if there is more than one piece).</summary>
    public void ExternalDropText(string text)
    {
        if (DragExternal)
        {
            DragInfo.Text = DragInfo.Text == null ? text : DragInfo.Text + text;
        }
    }

    // Whether the element is the scrim made just before this dialog, over the window behind it.
    private bool IsScrimOf(int node, int modal) =>
        _nodes[node].Scrim && _nodes[node].Parent == _nodes[modal].Parent && _nodes[node].NextSibling == modal;

    /// <summary>
    /// After the drag moved (or content scrolled under it): the drop target now under the pointer
    /// (<paramref name="hitVisualId"/>, hit-tested without the preview), where in it the pointer is, and
    /// the hover. Returns true: the app should describe the window again for the new position.
    /// </summary>
    public bool DragTrack(int hitVisualId)
    {
        if (!DragActive)
        {
            return false;
        }

        DragState drag = DragInfo;
        int target = -1;
        int modal = TopModal();
        for (int node = NodeOf(hitVisualId); node >= 0; node = _nodes[node].Parent)
        {
            // While a dialog is open only what's in it takes a drop, and its scrim (which takes the dialog's files),
            // though it's made inside a drop zone of the page.
            bool outside = modal >= 0 && !IsInside(node, modal);
            if (_nodes[node].Disabled || (outside && !IsScrimOf(node, modal)))
            {
                break;
            }

            if (_external ? _nodes[node].HasFileDrop : _nodes[node].HasDrop)
            {
                target = node;
                break;
            }

            if (outside)
            {
                break;
            }
        }

        int scroller = -1;
        for (int node = NodeOf(hitVisualId); node >= 0; node = _nodes[node].Parent)
        {
            if (modal >= 0 && !IsInside(node, modal))
            {
                break;
            }

            if ((_nodes[node].Layout.Scroll & ScrollMode.Vertical) != 0)
            {
                scroller = node;
                break;
            }
        }

        // Dragged out above or below the list being scrolled, the pointer is over what's around it (the page), and
        // the list goes on scrolling, faster the further out, until the pointer is over another scroller of its own.
        bool around = scroller < 0 || (_autoScroll >= 0 && IsInside(_autoScroll, scroller));
        if (!(around && PastEndOf(_autoScroll, drag.Point)))
        {
            _autoScroll = scroller;
        }

        if (target != _dragTarget)
        {
            _semanticChanges++;
        }

        _dragTarget = target;
        if (_hovered != target)
        {
            int old = _hovered;
            _hovered = target;
            if (old >= 0)
            {
                SyncPaint(old, interaction: true);
            }

            if (target >= 0)
            {
                SyncPaint(target, interaction: true);
            }
        }

        _tooltipOwner = -1;
        drag.OverTarget = target >= 0;
        if (target >= 0)
        {
            RectF bounds = _nodes[target].Rect;
            if (Snapshot != null && Snapshot.TryGetBounds(target + 1, out RectF presented))
            {
                bounds = presented;
            }

            Vector2 point = drag.Point;
            if (Snapshot != null && Snapshot.TryMapToLocal(target + 1, point.X, point.Y, out Vector2 local))
            {
                point = local;
            }

            drag.TargetPoint = new Vector2(point.X - bounds.X, point.Y - bounds.Y);
            drag.TargetSize = new Vector2(bounds.Width, bounds.Height);
            drag.Slot = _external ? -1 : SlotIn(target, drag);
            int field = EditorAbove(NodeOf(hitVisualId));
            bool fieldTakes = field >= 0 && (IsInside(field, target) || IsInside(target, field));
            drag.TextIndex = fieldTakes ? EditorIndexAt(field, drag.Point.X, drag.Point.Y, Snapshot) : -1;
            ShowDropCaret(fieldTakes ? field : -1, drag.TextIndex);
            _ui!.DragTarget = _external ? _fileDrops[target] : _drops[target];
            _ui.HasDragTarget = true;
        }
        else
        {
            drag.TargetPoint = drag.TargetSize = default;
            drag.Slot = drag.TextIndex = -1;
            ShowDropCaret(-1, 0);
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
        int target = _dragTarget;
        if (!DragActive || target < 0 || !_nodes[target].Alive || _nodes[target].Disabled)
        {
            return false;
        }

        if (_external && DragInfo.Files.Count == 0 && DragInfo.Text == null)
        {
            return false;
        }

        if (_external ? !_nodes[target].HasFileDrop : !_nodes[target].HasDrop)
        {
            return false;
        }

        message = _external ? _fileDrops[target] : _drops[target];
        DragInfo.Dropped = true;
        if (_nodes[target].Part == ControlPart.ColumnTitles
            && _controls[target] is TableState table
            && table == _movingTable
            && table.MovingColumn >= 0
            && DragInfo.Slot >= 0)
        {
            int column = table.MovingColumn;
            table.MoveColumn(column, DragInfo.Slot);
            table.Ask(TableAction.MoveColumn, column);
        }

        return true;
    }

    private TableState? _movingTable; // the table whose title is being dragged

    // While a drag is over a text field that takes its drop, the window's caret shows where in the text it would
    // land, as a native editor's does; the focused field's own caret, and its selection, come back once it leaves.
    // field -1: none.
    private void ShowDropCaret(int field, int index)
    {
        if (_dropCaret >= 0 && _dropCaret != field)
        {
            int left = _dropCaret;
            _dropCaret = -1;
            if (_focused >= 0 && _editors[_focused] != null && _nodes[_focused].HasSentCaret)
            {
                // Its caret as last sent; its selection was never taken, and nothing scrolls back to it.
                Vector3 caret = _nodes[_focused].SentCaret;
                Send(CompositorCommand.Caret(_focused + 1, caret.X, caret.Y, caret.Z, _now));
            }
            else if (left < _highWater && _nodes[left].Alive)
            {
                Send(CompositorCommand.Caret(left + 1, 0, 0, 0, _now));
            }
        }

        if (field < 0 || _texts[field] is not { } layout || !_nodes[field].HasRect)
        {
            return;
        }

        ref Node node = ref _nodes[field];
        ref LayoutStyle style = ref node.Layout;
        float contentW = MathF.Max(0, node.Rect.Width - style.Padding.Horizontal);
        float contentH = MathF.Max(0, node.Rect.Height - style.Padding.Vertical);
        float originX = node.Rect.X + style.Padding.Left - node.SentRect.X - node.EditScrollX;
        float originY = node.Rect.Y + style.Padding.Top - node.SentRect.Y + layout.PlaceOffsetY(contentH);
        int at = node.ShowsPlaceholder ? 0 : ToDisplay(_editors[field]!, index);
        Vector3 place = CaretPlace(layout, at, originX, originY, contentW);
        Send(CompositorCommand.Caret(field + 1, place.X, place.Y, place.Z, _now));
        _dropCaret = field;
    }

    /// <summary>
    /// Ends the drag (dropped or cancelled) and clears <see cref="Ui{TMsg}.Drag"/>. True if one was running.
    /// </summary>
    public bool DragEnd()
    {
        _dragCandidate = -1;
        if (!DragActive)
        {
            return false;
        }

        DragActive = _external = false;
        _dragTarget = -1;
        ShowDropCaret(-1, 0);
        if (_movingTable != null)
        {
            _movingTable.MovingColumn = -1;
            _movingTable = null;
        }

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
        // A list turned off, or behind a dialog opened, while the drag was held scrolls no more, as its drop is
        // turned down.
        int scroller = _autoScroll;
        int modal = TopModal();
        if (!DragActive
            || scroller < 0
            || !_nodes[scroller].Alive
            || _nodes[scroller].Disabled
            || _nodes[scroller].Inert
            || (modal >= 0 && !IsInside(scroller, modal))
            || Snapshot == null
            || !Snapshot.TryGetBounds(scroller + 1, out RectF bounds))
        {
            return false;
        }

        // An axis drag's point stops at the edge, but how far past it the pointer has gone sets the speed.
        Vector2 point = DragInfo.Axis == DragAxis.Horizontal
            ? DragInfo.Point
            : new Vector2(DragInfo.Point.X, _dragPointer.Y);
        Snapshot.TryMapToLocal(scroller + 1, point.X, point.Y, out point);
        if (point.X < bounds.X || point.X > bounds.Right)
        {
            return false;
        }

        float zone = MathF.Min(32, bounds.Height / 4);
        // How far into the zone at the top (negative) or the bottom (positive) the pointer is, as a fraction of it.
        float depth = 0;
        if (point.Y < bounds.Y + zone)
        {
            depth = -(bounds.Y + zone - point.Y) / zone;
        }
        else if (point.Y > bounds.Bottom - zone)
        {
            depth = (point.Y - (bounds.Bottom - zone)) / zone;
        }

        if (depth == 0)
        {
            return false;
        }

        // Past the edge it speeds up with the distance, as in other apps: four times as fast at AutoScrollRamp
        // * 3 px out.
        float past = depth < 0 ? bounds.Y - point.Y : point.Y - bounds.Bottom;
        float most = 1 + (MathF.Max(past, 0) / AutoScrollRamp);
        depth = Math.Clamp(depth, -MathF.Min(most, 4), MathF.Min(most, 4));
        Snapshot.TryGetScrollOffset(scroller + 1, out Vector2 offset);
        float max = _nodes[scroller].HasSentExtent ? _nodes[scroller].SentExtent.Y - _nodes[scroller].Rect.Height : 0;
        if (depth < 0 ? offset.Y <= 0.5f : offset.Y >= max - 0.5f)
        {
            return false;
        }

        _now = now;
        // Only this container moves: at its end the rest of a step doesn't go on to the page around it.
        Send(CompositorCommand.ScrollWithin(scroller + 1, 0, depth * AutoScrollSpeed * dt, now));
        return true;
    }

    // Whether the pointer is above or below the scroller, within its width: dragged out past its top or bottom.
    private bool PastEndOf(int scroller, Vector2 point)
    {
        if (scroller < 0
            || !_nodes[scroller].Alive
            || Snapshot == null
            || !Snapshot.TryGetBounds(scroller + 1, out RectF bounds)
            || !Snapshot.TryMapToLocal(scroller + 1, point.X, point.Y, out point))
        {
            return false;
        }

        return point.X >= bounds.X && point.X <= bounds.Right && (point.Y < bounds.Y || point.Y > bounds.Bottom);
    }

    // Drag previews (and their content) are left out of hit tests. Few nodes: collected after each update.
    private void CollectNoHit()
    {
        _noHitCount = 0;
        for (int i = 0; i < _overlayCount; i++)
        {
            int overlay = _overlays[i];
            if (_nodes[overlay].Alive && _nodes[overlay].Follow)
            {
                AddNoHit(overlay);
            }
        }
    }

    private void AddNoHit(int node)
    {
        if (_noHitCount == _noHit.Length)
        {
            Array.Resize(ref _noHit, _noHitCount * 2);
        }

        _noHit[_noHitCount++] = node + 1;
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            AddNoHit(child);
        }
    }
}
