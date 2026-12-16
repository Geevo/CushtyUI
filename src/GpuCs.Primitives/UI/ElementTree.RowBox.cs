using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Platform;

namespace GpuCs.UI;

// A box over a list's rows (RowsState.DrawsBox): a press on a row anywhere but a control in it, or under the rows, that
// moves on past a few px draws a box from the press to the pointer, and the list hears the rows it spans, as a file
// manager's details view does. Shift is a Shift+click and starts no box. Held at the rows' top or bottom edge, or past
// it, the rows scroll, faster the further in, and the box keeps its corner on the row it started on.
public sealed partial class ElementTree<TMsg>
{
    // How far the pointer moves from the press before the box starts, so a click that wobbles stays a click.
    private const float BoxStartDistance = 5;
    // How close to the rows' top or bottom edge the pointer scrolls them, and how fast: a step a frame of half the
    // px it is in from there, plus two, at most 40.
    private const float BoxScrollZone = 24;
    private const float BoxScrollMax = 40;

    private int _boxBody = -1; // the list a held press may draw a box on, or -1
    private bool _boxing; // the pointer went far enough: the box is drawn
    private Vector2 _boxPress; // where the press was, in the window
    private Vector2 _boxStart; // and in the rows' content, so it keeps its row as they scroll
    private Vector2 _boxPoint; // the pointer, in the window

    /// <summary>A box over a list's rows is being drawn.</summary>
    public bool RowBoxing => _boxing;

    /// <summary>
    /// A press that may start a box over a list's rows (<see cref="RowsState.DrawsBox"/>): on a row but not on a
    /// control in it, or on the list under its rows. A row press is one now, as a click is, <paramref name="deliver"/>
    /// and <paramref name="message"/> saying what the app hears. False for any other press, a Shift+press, a
    /// double click, or a row that is dragged itself.
    /// </summary>
    public bool RowBoxPress(
        int hitVisualId,
        float x,
        float y,
        KeyModifiers modifiers,
        int clicks,
        double now,
        out bool deliver,
        out TMsg message)
    {
        deliver = false;
        message = default;
        _boxBody = -1;
        _boxing = false;
        if (clicks > 1 || (modifiers & KeyModifiers.Shift) != 0 || Snapshot == null)
        {
            return false;
        }

        int node = _nodes.OfVisual(hitVisualId);
        int row = -1;
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].Disabled)
            {
                return false;
            }

            if (IsListContainer(node))
            {
                break;
            }

            if (IsListRow(node))
            {
                if (_nodes[node].Draggable || HandlerAbove(node, InputKind.Drag) == node)
                {
                    return false; // the row is dragged itself
                }

                row = node;
                continue;
            }

            if (_nodes[node].HasClick
                || _nodes[node].Draggable
                || _fields.At(node) != null
                || IsInputControl(node)
                || _nodes[node].Overlay)
            {
                return false; // a control in a row, or on the list
            }
        }

        if (node < 0 || RowsAt(node) is not { BoxesRows: true } rows)
        {
            return false;
        }

        if (!Snapshot.TryGetBounds(node + 1, out RectF bounds))
        {
            return false;
        }

        Now = now;
        LastCommands = 0;
        rows.FireBoxPress(this, ControlOf(node), onRow: row >= 0, modifiers);
        if (row >= 0)
        {
            deliver = PressRow(row, cell: -1, modifiers, clicks: 1, out message);
        }
        else
        {
            FocusForPress(node);
        }

        _boxBody = node;
        _boxPress = _boxPoint = new Vector2(x, y);
        _boxStart = ContentPoint(node, bounds, x, y);
        return true;
    }

    /// <summary>
    /// The pointer moved while a press <see cref="RowBoxPress"/> took is held: past a few px from the press, the box
    /// is drawn to it and the list hears the rows it spans. True while such a press is held (the move is the box's).
    /// </summary>
    public bool RowBoxMove(float x, float y)
    {
        if (_boxBody < 0)
        {
            return false;
        }

        if (!BoxStillHeld())
        {
            LetGoOfBox();
            return false;
        }

        _boxPoint = new Vector2(x, y);
        if (!_boxing)
        {
            if (Vector2.Distance(_boxPress, _boxPoint) < BoxStartDistance)
            {
                return true;
            }

            _boxing = true;
        }

        SpanRows(ends: false);
        return true;
    }

    /// <summary>The pointer is where the rows being boxed scroll: start the auto-scroll timer.</summary>
    public bool RowBoxAtEdge => _boxing && BoxScrollStep() != 0;

    /// <summary>
    /// While the box is held at its rows' top or bottom edge, or past it, scrolls them a step of
    /// <paramref name="dt"/> seconds, what the last step brought under the box with it. False when the pointer is
    /// away from the edges or the rows can't go further: nothing to repeat.
    /// </summary>
    public bool RowBoxAutoScroll(float dt, double now)
    {
        if (!_boxing || Snapshot == null)
        {
            return false;
        }

        if (!BoxStillHeld())
        {
            LetGoOfBox();
            return false;
        }

        Now = now;
        SpanRows(ends: false);
        float step = BoxScrollStep() * dt * 60;
        if (step == 0)
        {
            return false;
        }

        int body = _boxBody;
        Snapshot.TryGetScrollOffset(body + 1, out Vector2 offset);
        float max = _nodes[body].HasSentExtent ? _nodes[body].SentExtent.Y - _nodes[body].Rect.Height : 0;
        if (step < 0 ? offset.Y <= 0.5f : offset.Y >= max - 0.5f)
        {
            return false;
        }

        Send(CompositorCommand.ScrollWithin(body + 1, 0, step, now));
        return true;
    }

    /// <summary>
    /// The button was released over a press <see cref="RowBoxPress"/> took: the box goes. True if there was one.
    /// </summary>
    public bool RowBoxRelease()
    {
        if (_boxBody < 0)
        {
            return false;
        }

        if (_boxing && BoxStillHeld())
        {
            SpanRows(ends: true);
            _boxing = false;
        }

        LetGoOfBox();
        return true;
    }

    // Whether the list a box is held on still takes it: not gone, turned off or under a modal opened while held, as
    // it would then take no press.
    private bool BoxStillHeld()
    {
        int body = _boxBody;
        int modal = TopModal();
        bool underModal = modal >= 0 && !_nodes.IsInside(body, modal);
        return _nodes[body].Alive && !_nodes[body].Disabled && !_nodes[body].Inert && !underModal;
    }

    // The box goes where it is, what it did to the rows staying done, and the rest of the drag is the pointer's own.
    private void LetGoOfBox()
    {
        if (_boxing && _nodes[_boxBody].Alive && RowsAt(_boxBody) is { } rows)
        {
            rows.FireBoxCancel(this, ControlOf(_boxBody));
        }

        _boxBody = -1;
        _boxing = false;
    }

    // The px a frame the rows scroll with the pointer where it is: up (negative), down, or none.
    private float BoxScrollStep()
    {
        if (Snapshot == null || !Snapshot.TryGetBounds(_boxBody + 1, out RectF bounds))
        {
            return 0;
        }

        float zone = MathF.Min(BoxScrollZone, bounds.Height / 4);
        float into = 0;
        if (_boxPoint.Y < bounds.Y + zone)
        {
            into = -(bounds.Y + zone - _boxPoint.Y);
        }
        else if (_boxPoint.Y > bounds.Bottom - zone)
        {
            into = _boxPoint.Y - (bounds.Bottom - zone);
        }

        if (into == 0)
        {
            return 0;
        }

        return MathF.CopySign(MathF.Min(BoxScrollMax, (MathF.Abs(into) / 2) + 2), into);
    }

    // The keyboard's focus to the row at the box's end, as a click on it gives it, so an arrow goes on from there.
    // Not revealed: the row is under the pointer, and the rows may be scrolling under the box.
    private void FocusBoxRow(int body, int row)
    {
        int node = RowNode(body, row);
        if (node < 0)
        {
            return;
        }

        SetFocus(node);
        if (_focused == node)
        {
            _quietFocus = true;
            SyncPaint(node, interaction: true);
        }
    }

    // A point in the window, in the body's rows: where it is in the body plus how far the rows have scrolled.
    private Vector2 ContentPoint(int body, RectF bounds, float x, float y)
    {
        Snapshot!.TryGetScrollOffset(body + 1, out Vector2 offset);
        return new Vector2(x - bounds.X + offset.X, y - bounds.Y + offset.Y);
    }

    // The box from its start to the pointer, clipped to the rows' view: the list hears which rows it spans, and the row
    // the keyboard is then on has the focus.
    private void SpanRows(bool ends)
    {
        int list = _boxBody;
        if (Snapshot == null || RowsAt(list) is not { } rows || !Snapshot.TryGetBounds(list + 1, out RectF bounds))
        {
            return;
        }

        ref Node node = ref _nodes[list];
        Vector2 end = ContentPoint(list, bounds, _boxPoint.X, _boxPoint.Y);
        float padding = node.Layout.Padding.Top;
        float stride = node.VRowHeight + node.Layout.Gap;
        float top = MathF.Min(_boxStart.Y, end.Y) - padding;
        float bottom = MathF.Max(_boxStart.Y, end.Y) - padding;
        int first = (int)MathF.Floor(top / stride);
        int last = (int)MathF.Floor(bottom / stride);
        int count = node.VDataCount;
        bool spans = count > 0 && bottom >= 0 && first < count;
        first = spans ? Math.Max(0, first) : 0;
        last = spans ? Math.Min(last, count - 1) : -1;

        // In the control's own place, from where it started, as the rows scrolled since.
        Snapshot.TryGetScrollOffset(list + 1, out Vector2 offset);
        var from = new Vector2(_boxStart.X - offset.X + bounds.X, _boxStart.Y - offset.Y + bounds.Y);
        float left = MathF.Max(MathF.Min(from.X, _boxPoint.X), bounds.X);
        float right = MathF.Min(MathF.Max(from.X, _boxPoint.X), bounds.Right);
        float upper = MathF.Max(MathF.Min(from.Y, _boxPoint.Y), bounds.Y);
        float lower = MathF.Min(MathF.Max(from.Y, _boxPoint.Y), bounds.Bottom);
        int control = ControlOf(list);
        RectF place = Snapshot.TryGetBounds(control + 1, out RectF controlBounds) ? controlBounds : bounds;
        var box = new RectF(left - place.X, upper - place.Y, MathF.Max(0, right - left), MathF.Max(0, lower - upper));

        rows.FireBox(this, control, box, first, last, up: end.Y < _boxStart.Y, ends);
        if (rows.RowNow >= 0 && (_focused < 0 || !IsListRow(_focused) || RowOf(_focused) != rows.RowNow))
        {
            FocusBoxRow(list, rows.RowNow);
        }
    }
}
