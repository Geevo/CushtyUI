using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Platform;

namespace GpuCs.UI;

// A table's selection box: a press on a row anywhere but a control in it, or under the rows, that moves on past a few
// px draws a box from the press to the pointer and selects the rows it spans, as a file manager's details view does.
// Ctrl adds them to what was selected before; Shift is a Shift+click and starts no box. Held at the rows' top or bottom
// edge, or past it, the rows scroll, faster the further in, and the box keeps its corner on the row it started on.
public sealed partial class ElementTree<TMsg>
{
    // How far the pointer moves from the press before the box starts, so a click that wobbles stays a click.
    private const float BoxStartDistance = 5;
    // How close to the rows' top or bottom edge the pointer scrolls them, and how fast: a step a frame of half the
    // px it is in from there, plus two, at most 40.
    private const float BoxScrollZone = 24;
    private const float BoxScrollMax = 40;

    private int _boxBody = -1; // the table body a held press may draw a box on, or -1
    private bool _boxing; // the pointer went far enough: the box is drawn
    private bool _boxAdds; // Ctrl was held: the box adds to the selection before it
    private Vector2 _boxPress; // where the press was, in the window
    private Vector2 _boxStart; // and in the rows' content, so it keeps its row as they scroll
    private Vector2 _boxPoint; // the pointer, in the window

    /// <summary>A table's selection box is being drawn.</summary>
    public bool TableBoxing => _boxing;

    /// <summary>
    /// A press that may start a table's selection box (see <see cref="TableState.SelectionBox"/>): on a row but not on
    /// a control in it, or on the table under its rows. A row press selects as a click does now, one under the rows
    /// clears the selection (without Ctrl); <paramref name="deliver"/> and <paramref name="message"/> say what the app
    /// hears. False for any other press, a Shift+press, a double click, or a row that is dragged itself.
    /// </summary>
    public bool TableBoxPress(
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

        int node = NodeOf(hitVisualId);
        int row = -1;
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].Disabled)
            {
                return false;
            }

            if (_nodes[node].Part == ControlPart.TableBody && _controls[node] is TableState)
            {
                break;
            }

            if (row >= 0)
            {
                return false; // a row, but not a table's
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
                || _editors[node] != null
                || IsInputControl(node)
                || _nodes[node].Overlay)
            {
                return false; // a control in a row, or on the table
            }
        }

        // A table that chooses cells chooses one: no box.
        if (node < 0
            || _controls[node] is not TableState { Selectable: true, SelectionBox: true, CellSelection: false } table)
        {
            return false;
        }

        if (!Snapshot.TryGetBounds(node + 1, out RectF bounds))
        {
            return false;
        }

        _now = now;
        LastCommands = 0;
        bool ctrl = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        table.KeepForBox(); // what a Ctrl box adds to, before the press changes it
        if (row >= 0)
        {
            PressRow(row, chevron: false, modifiers, clicks: 1, out message);
            deliver = true;
        }
        else
        {
            FocusForPress(node);
            if (!ctrl && table.SelectedCount > 0)
            {
                table.ClearSelection();
                table.Ask(TableAction.Select, -1);
                message = _clicks[node];
                deliver = true;
            }
        }

        _boxBody = node;
        _boxAdds = ctrl;
        _boxPress = _boxPoint = new Vector2(x, y);
        _boxStart = ContentPoint(node, bounds, x, y);
        return true;
    }

    /// <summary>
    /// The pointer moved while a press <see cref="TableBoxPress"/> took is held: past a few px from the press, the box
    /// is drawn to it and selects the rows it spans. True while such a press is held (the move is the box's);
    /// <paramref name="deliver"/> when the selection changed.
    /// </summary>
    public bool TableBoxMove(float x, float y, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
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

        deliver = BoxSelect(out message);
        return true;
    }

    /// <summary>The pointer is where the rows of the table being boxed scroll: start the auto-scroll timer.</summary>
    public bool TableBoxAtEdge => _boxing && BoxScrollStep() != 0;

    /// <summary>
    /// While the box is held at its rows' top or bottom edge, or past it, scrolls them a step of
    /// <paramref name="dt"/> seconds and selects what the last step brought under the box. False when the pointer is
    /// away from the edges or the rows can't go further: nothing to repeat.
    /// </summary>
    public bool TableBoxAutoScroll(float dt, double now, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        if (!_boxing || Snapshot == null)
        {
            return false;
        }

        if (!BoxStillHeld())
        {
            LetGoOfBox();
            return false;
        }

        _now = now;
        deliver = BoxSelect(out message);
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
    /// The button was released over a press <see cref="TableBoxPress"/> took: the box goes, its rows staying selected.
    /// True if there was one; <paramref name="deliver"/> when a box was drawn, its <see cref="TableAction.Select"/>
    /// with <see cref="TableState.Boxing"/> false.
    /// </summary>
    public bool TableBoxRelease(out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        if (_boxBody < 0)
        {
            return false;
        }

        if (_boxing && BoxStillHeld())
        {
            BoxSelect(out _);
            if (_controls[_boxBody] is TableState held)
            {
                held.Ask(TableAction.Select, held.FocusRow); // the box let go, its last change with it
                message = _clicks[_boxBody];
                deliver = true;
            }
        }

        if (_controls[_boxBody] is TableState table && table.BoxShown)
        {
            table.BoxShown = false;
            _renderRequested = true;
        }

        _boxBody = -1;
        _boxing = false;
        return true;
    }

    // Whether the table a box is held on still takes it: not gone, turned off or under a modal opened while held, as
    // it would then take no press.
    private bool BoxStillHeld()
    {
        int body = _boxBody;
        int modal = TopModal();
        bool underModal = modal >= 0 && !IsInside(body, modal);
        return _nodes[body].Alive && !_nodes[body].Disabled && !_nodes[body].Inert && !underModal;
    }

    // The box goes where it is, the rows it selected staying selected, and the rest of the drag is the pointer's own.
    private void LetGoOfBox()
    {
        if (_controls[_boxBody] is TableState table && table.BoxShown)
        {
            table.BoxShown = false;
            _renderRequested = true;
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

    // The box from its start to the pointer: the rows it spans selected (with those before it, for Ctrl), the row at
    // the pointer's end focused, and the box drawn clipped to the rows' view. True if the selection changed.
    private bool BoxSelect(out TMsg message)
    {
        message = default;
        int body = _boxBody;
        if (Snapshot == null
            || _controls[body] is not TableState table
            || !Snapshot.TryGetBounds(body + 1, out RectF bounds))
        {
            return false;
        }

        Vector2 end = ContentPoint(body, bounds, _boxPoint.X, _boxPoint.Y);
        float padding = _nodes[body].Layout.Padding.Top;
        float rowHeight = MathF.Max(1, table.RowHeight);
        float top = MathF.Min(_boxStart.Y, end.Y) - padding;
        float bottom = MathF.Max(_boxStart.Y, end.Y) - padding;
        int first = (int)MathF.Floor(top / rowHeight);
        int last = (int)MathF.Floor(bottom / rowHeight);
        bool spans = table.Count > 0 && bottom >= 0 && first < table.Count;
        first = Math.Clamp(first, 0, Math.Max(0, table.Count - 1));
        last = Math.Clamp(last, 0, Math.Max(0, table.Count - 1));
        bool changed = table.SelectBox(spans ? first : 0, spans ? last : -1, _boxAdds);
        if (changed)
        {
            int focus = end.Y >= _boxStart.Y ? last : first;
            int anchor = end.Y >= _boxStart.Y ? first : last;
            if (spans)
            {
                table.FocusRow = focus;
                table.Anchor = anchor;
                FocusBoxRow(body, focus);
            }

            table.Ask(TableAction.Select, spans ? focus : -1);
            message = _clicks[body];
        }

        // The box in the table's own place (the body's parent), from where it started, as the rows scrolled since.
        Snapshot.TryGetScrollOffset(body + 1, out Vector2 offset);
        var from = new Vector2(_boxStart.X - offset.X + bounds.X, _boxStart.Y - offset.Y + bounds.Y);
        float left = MathF.Max(MathF.Min(from.X, _boxPoint.X), bounds.X);
        float right = MathF.Min(MathF.Max(from.X, _boxPoint.X), bounds.Right);
        float upper = MathF.Max(MathF.Min(from.Y, _boxPoint.Y), bounds.Y);
        float lower = MathF.Min(MathF.Max(from.Y, _boxPoint.Y), bounds.Bottom);
        int tableNode = _nodes[body].Parent;
        RectF place = tableNode >= 0 && Snapshot.TryGetBounds(tableNode + 1, out RectF tableBounds)
            ? tableBounds
            : bounds;
        var box = new RectF(left - place.X, upper - place.Y, MathF.Max(0, right - left), MathF.Max(0, lower - upper));
        if (!table.BoxShown || table.Box != box)
        {
            table.Box = box;
            table.BoxShown = true;
            _renderRequested = true;
        }

        return changed;
    }
}
