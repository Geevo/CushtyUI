using System.Numerics;

namespace CushtyUI;

// Drag and drop: a Draggable element moved inside the window onto an OnDrop target, or files and text dragged in from
// another app onto an OnFileDrop target. DragDrop follows the drag and DragScroll scrolls what it's held at the edge
// of; here the target shows, a control hears of its part and the app's messages are found. The host routes pointer and
// drop events here and re-renders when told to.
internal sealed partial class ElementTree<TMsg>
{
    private readonly DragDrop _drag;
    private readonly DragScroll _dragScroll;
    private ControlState? _dragControl; // the control whose part is being dragged
    private RowsState? _dropList; // the list of rows that is the drop target itself, and the row the drag is over
    private int _dropRow = -1;

    /// <summary>
    /// How far (logical px) the pointer must move with the button held before a press becomes a drag.
    /// </summary>
    public const float DragThreshold = DragDrop.Threshold;

    /// <summary>
    /// Autoscroll speed (logical px per second) with the pointer at, or past, a scroll container's edge.
    /// </summary>
    public const float AutoScrollSpeed = DragScroll.EdgeSpeed;

    /// <summary>
    /// How far past a scroll container's edge (logical px) the pointer goes for each step up in autoscroll speed: one
    /// more <see cref="AutoScrollSpeed"/> each, to four times it.
    /// </summary>
    public const float AutoScrollRamp = DragScroll.Ramp;

    /// <summary>A drag is in progress (in-app or from another app).</summary>
    public bool DragActive => _drag.IsActive;

    /// <summary>The drag in progress came from another app.</summary>
    public bool DragExternal => _drag.IsExternal;

    /// <summary>Visual ids of drag previews and everything in them: hit tests skip them.</summary>
    public ReadOnlySpan<int> NoHitVisualIds => _drag.NoHitVisualIds;

    /// <summary>Visual id of the drop target under the drag, or -1.</summary>
    public int DragTargetVisualId => _drag.Target >= 0 ? _drag.Target + 1 : -1;

    /// <summary>
    /// A left press at (x, y) on <paramref name="hitVisualId"/>: remembers the drag source under it, if any.
    /// </summary>
    public void DragPress(int hitVisualId, float x, float y) =>
        _drag.Press(_nodes.OfVisual(hitVisualId), new Vector2(x, y));

    /// <summary>
    /// The pointer moved to (x, y) with the left button held. True if the move belongs to a drag: one already
    /// running, or one this move started (the press on the source is then cancelled, so no click follows).
    /// </summary>
    public bool DragMove(float x, float y)
    {
        if (!_drag.MoveTo(new Vector2(x, y), out int started))
        {
            return false;
        }

        if (started < 0)
        {
            return true;
        }

        _heldRow = -1;
        int pressed = _pointer.Release();
        if (pressed >= 0)
        {
            SyncPaint(pressed, interaction: true);
        }

        int around = _parts.Around(started);
        if (around >= 0)
        {
            _dragControl = ControlAt(around);
            _dragControl!.SetDragged(_parts.NumberOf(around, started));
        }

        _dragScroll.Reset();
        _semanticChanges++;
        return true;
    }

    /// <summary>Files or text are being dragged in from another app (the first drop event of a drag).</summary>
    public void ExternalDragBegin()
    {
        if (DragExternal)
        {
            return;
        }

        DragEnd();
        _drag.BeginExternal();
        _dragScroll.Reset();
    }

    /// <summary>Where an external drag is (window logical px).</summary>
    public void ExternalDragMove(float x, float y)
    {
        if (DragExternal)
        {
            _drag.MoveExternalTo(new Vector2(x, y));
        }
    }

    /// <summary>A file path delivered by an external drop.</summary>
    public void ExternalDropFile(string path)
    {
        if (DragExternal)
        {
            _drag.State.FileList.Add(path);
        }
    }

    /// <summary>Text delivered by an external drop (appended if there is more than one piece).</summary>
    public void ExternalDropText(string text)
    {
        if (DragExternal)
        {
            _drag.State.Text += text;
        }
    }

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

        int hit = _nodes.OfVisual(hitVisualId);
        DragState drag = _drag.State;
        if (_drag.Track(hit))
        {
            _semanticChanges++;
        }

        _dragScroll.Over(hit, drag.Point);
        int target = _drag.Target;
        ShowDragOver(target);
        ShowDropRow(target, hit);

        // A drop on a text field goes in where the pointer is, if the field is in the target or is round it.
        int field = target >= 0 ? _fields.Above(hit) : -1;
        bool fieldTakes = field >= 0 && (_nodes.IsInside(field, target) || _nodes.IsInside(target, field));
        drag.TextIndex = fieldTakes ? _fields.IndexAt(field, drag.Point.X, drag.Point.Y, Snapshot) : -1;
        _fields.ShowDrop(fieldTakes ? field : -1, drag.TextIndex, _focus.Node);
        _ui!.HasDragTarget = target >= 0;
        if (target >= 0)
        {
            _ui.DragTarget = DropMessage(target);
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
        if (!_drag.TryDrop())
        {
            return false;
        }

        int target = _drag.Target;
        message = DropMessage(target);
        int around = _parts.Around(target);
        if (around >= 0)
        {
            ControlAt(around)!.FireDrop(this, around, _parts.Holding(around, target), _drag.State.Slot);
        }

        return true;
    }

    /// <summary>
    /// Ends the drag (dropped or cancelled) and clears <see cref="Ui{TMsg}.Drag"/>. True if one was running.
    /// </summary>
    public bool DragEnd()
    {
        _heldRow = -1;
        if (!_drag.End())
        {
            return false;
        }

        _dragScroll.Reset();
        _fields.ShowDrop(-1, 0, _focus.Node);
        _dragControl?.SetDragged(null);
        _dragControl = null;
        ShowDragOver(-1);
        ShowDropRow(-1, -1);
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
        if (!DragActive)
        {
            return false;
        }

        Now = now;
        // An axis drag's point stops at the edge, but how far past it the pointer has gone sets the speed.
        DragState drag = _drag.State;
        bool down = drag.Axis != DragAxis.Horizontal;
        return _dragScroll.Step(down ? new Vector2(drag.Point.X, _drag.Pointer.Y) : drag.Point, dt);
    }

    // A list that is the target itself hears which of its rows the drag is over, and the row shows it.
    private void ShowDropRow(int target, int hit)
    {
        RowsState? list = target >= 0 ? RowsOf(target) : null;
        if (_dropList != list)
        {
            _dropList?.DropRow = -1;
            _dropList = list;
        }

        int row = list != null ? RowIn(target, hit) : -1;
        list?.DropRow = row >= 0 ? RowOf(row) : -1;
        if (row >= 0)
        {
            DragState drag = _drag.State;
            drag.InUpperHalf = _onScreen.PointIn(row, drag.Point).Y < _onScreen.BoundsOf(row).Height / 2;
        }

        int old = _dropRow;
        _dropRow = row;
        if (old == row)
        {
            return;
        }

        if (old >= 0 && _nodes[old].Alive)
        {
            SyncPaint(old, interaction: true);
        }

        if (row >= 0)
        {
            SyncPaint(row, interaction: true);
        }
    }

    private TMsg DropMessage(int target) => DragExternal ? _fileDrops[target] : _drops[target];

    // The drop target shows as what the pointer is over does, and no tooltip with it.
    private void ShowDragOver(int target)
    {
        _pointer.TooltipOwner = -1;
        if (_pointer.Hovered == target)
        {
            return;
        }

        int old = _pointer.Hover(target);
        if (old >= 0)
        {
            SyncPaint(old, interaction: true);
        }

        if (target >= 0)
        {
            SyncPaint(target, interaction: true);
        }
    }
}
