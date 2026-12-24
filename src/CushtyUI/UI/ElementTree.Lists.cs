using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Platform;

namespace CushtyUI;

// Trees and tables: rows are one Tab stop over the app's data. Moving past the realised rows reveals the target row
// and focuses it once the next description realises it; while the focused row is scrolled out of the window, the
// list itself holds the focus (drawing no ring) and gives it back when the row returns.
internal sealed partial class ElementTree<TMsg>
{
    // Focus moved to a row by a press on it, not by a key.
    private bool _pressingRow;

    // The draggable row under a held left button, and its number then, or -1: gone once a drag starts.
    private int _heldRow = -1;
    private int _heldRowNumber;

    // The control whose rows this virtual list holds: the list itself, or what it's made right in.
    private RowsState? RowsAt(int list)
    {
        if (!_nodes[list].Virtual)
        {
            return null;
        }

        int parent = _nodes[list].Parent;
        return ControlAt(list) as RowsState ?? (parent >= 0 ? ControlAt(parent) as RowsState : null);
    }

    // The element with that control.
    private int ControlOf(int list) => ControlAt(list) is RowsState ? list : _nodes[list].Parent;

    private bool IsListContainer(int node) => RowsAt(node) != null;

    // The rows of the element with their control, or of the virtual list they're made right in.
    private RowsState? RowsOf(int node) => ControlAt(node) as RowsState ?? RowsAt(node);

    // The row of a list (RowsOf) that an element is, or is in, or -1.
    private int RowIn(int list, int node)
    {
        while (node >= 0 && node != list)
        {
            if (IsListRow(node) && (_nodes[node].Parent == list || ControlOf(_nodes[node].Parent) == list))
            {
                return node;
            }

            node = _nodes[node].Parent;
        }

        return -1;
    }

    // A row is made right in its list, and has its number.
    private bool IsListRow(int node) =>
        _nodes[node].HasInput
            && _inputs[node].ClickPart != null
            && _nodes[node].Parent is >= 0 and int list
            && IsListContainer(list);

    // The list of rows the focus is on, on one of its rows and not a control in one, or -1.
    private int FocusedList()
    {
        if (_focus.Node < 0 || _focus.Node >= _nodes.HighWater || !_nodes[_focus.Node].Alive)
        {
            return -1;
        }

        if (IsListContainer(_focus.Node))
        {
            return _focus.Node;
        }

        return IsListRow(_focus.Node) ? _nodes[_focus.Node].Parent : -1;
    }

    private int RowOf(int node) => _inputs[node].ClickPart!.Value;

    // The realised element of a list's row, or -1.
    private int RowNode(int list, int row)
    {
        if (row < 0)
        {
            return -1;
        }

        for (int child = _nodes[list].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Alive && _nodes[child].HasInput && _inputs[child].ClickPart == row)
            {
                return child;
            }
        }

        return -1;
    }

    // What in a row shows the focus ring for it, or -1.
    private int RingCellOf(int row)
    {
        for (int child = _nodes[row].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Alive && _nodes[child].RingsForParent)
            {
                return child;
            }
        }

        return -1;
    }

    // The element at this place in a row, or -1.
    private int CellAt(int row, int place)
    {
        int cell = place >= 0 ? _nodes[row].FirstChild : -1;
        for (; cell >= 0 && place > 0; place--)
        {
            cell = _nodes[cell].NextSibling;
        }

        return cell;
    }

    // Which of a row's elements this is, counted from 0; -1 for none.
    private int PlaceInRow(int row, int cell)
    {
        if (cell < 0)
        {
            return -1;
        }

        int place = 0;
        for (int child = _nodes[row].FirstChild; child >= 0 && child != cell; child = _nodes[child].NextSibling)
        {
            place++;
        }

        return place;
    }

    // After an update: a list holding the focus for a row that is realised again gives it to the row; and a focused
    // row the app moved its list's current row from (a folder opened, its first row chosen) gives it to that row.
    private void RestoreListFocus()
    {
        if (_focus.Node >= 0 && IsListRow(_focus.Node))
        {
            int list = _nodes[_focus.Node].Parent;
            int current = RowsAt(list)!.RowNow;
            if (current >= 0 && current != RowOf(_focus.Node))
            {
                int was = _focus.Node;
                int focusRow = RowNode(list, current);
                _focus.HandTo(focusRow >= 0 ? focusRow : list); // the list holds it until the row is realised
                _semanticChanges++;
                SyncPaint(was, interaction: false);
                if (focusRow >= 0)
                {
                    SyncPaint(focusRow, interaction: false);
                }
            }

            return;
        }

        if (_focus.Node < 0 || !IsListContainer(_focus.Node))
        {
            return;
        }

        int row = RowNode(_focus.Node, RowsAt(_focus.Node)!.RowNow);
        if (row < 0)
        {
            return;
        }

        _focus.HandTo(row);
        _semanticChanges++;
        SyncPaint(row, interaction: false);
    }

    // The cell the ring went round last, in a list whose rows have one that shows it for them.
    private int _ringedCell = -1;

    // After an update: a key focuses a row before the render that says which of its cells shows the ring, so the row
    // took the ring meanwhile; once it has its cell, the ring is repainted onto it.
    private void RingChosenCell()
    {
        int cell = _focus.Node >= 0 && IsListRow(_focus.Node) ? RingCellOf(_focus.Node) : -1;
        if (cell == _ringedCell)
        {
            return;
        }

        _ringedCell = cell;
        if (_focus.Node >= 0)
        {
            SyncPaint(_focus.Node, interaction: false);
        }
    }

    // Moves the keyboard to a row: focuses it if realised (revealing it), else reveals where it will be and lets the
    // list hold the focus until the row comes.
    // Centred: a row out of view is scrolled to the middle rather than to the nearer edge (type-ahead's).
    private void FocusRow(int list, int row, bool quiet, bool centred = false)
    {
        int node = RowNode(list, row);
        if (node >= 0)
        {
            bool wasHere = _focus.Node == node;
            SetFocus(node);
            if (quiet)
            {
                HideRing();
            }
            else if (wasHere)
            {
                ShowRing();
            }

            RevealInScroller(node, centred);
            return;
        }

        SetFocus(list);
        const float Margin = 8;
        RectF slot = RowPlaces.RectOf(ref _nodes[list], row);
        var withMargin = new RectF(slot.X, slot.Y - Margin, slot.Width, slot.Height + (2 * Margin));
        Send(CompositorCommand.Reveal(list + 1, withMargin, Now, centred));
    }

    void IControlHost.MoveToRow(int node, int row, int cell, bool centred)
    {
        int list = VirtualListIn(node);
        if (list < 0)
        {
            return;
        }

        FocusRow(list, row, quiet: _pressingRow, centred);
        int built = cell >= 0 ? RowNode(list, row) : -1;
        if (built >= 0 && CellAt(built, cell) is >= 0 and int part)
        {
            RevealInScroller(part);
        }

        if (!_pressingRow)
        {
            HoldHover(list);
        }
    }

    // How many rows fit in the list, the last cut off not counted.
    int IControlHost.RowsInView(int node)
    {
        int list = VirtualListIn(node);
        if (list < 0)
        {
            return 0;
        }

        ref Node rows = ref _nodes[list];
        float view = rows.Rect.Height - rows.Layout.Padding.Vertical;
        return (int)(view / MathF.Max(1, rows.VRowHeight + rows.Layout.Gap));
    }

    /// <summary>
    /// A left press on a list of rows (<see cref="RowsState"/>): the list hears which row is under it, with Ctrl and
    /// Shift and how quickly it follows others. Returns true with the row's message if the list took the press.
    /// </summary>
    public bool ListPointerDown(int hitVisualId, KeyModifiers modifiers, int clicks, double now, out TMsg message)
    {
        message = default;
        _heldRow = -1;
        int node = _nodes.OfVisual(hitVisualId);
        int cell = -1;
        bool drags = false;
        for (; node >= 0; cell = node, node = _nodes[node].Parent)
        {
            if (_nodes[node].Disabled)
            {
                return false;
            }

            drags |= _nodes[node].Draggable;
            if (IsListRow(node))
            {
                break;
            }

            if (_nodes[node].HasClick || _fields.At(node) != null || IsInputControl(node) || _nodes[node].Overlay)
            {
                return false; // a control in a row
            }
        }

        if (node < 0)
        {
            return false;
        }

        Now = now;
        LastCommands = 0;
        bool taken = PressRow(node, PlaceInRow(node, cell), modifiers, clicks, out message, drags);
        if (taken && drags)
        {
            _heldRow = node;
            _heldRowNumber = RowOf(node);
        }

        return taken;
    }

    /// <summary>
    /// The left button was let go with no drag: the list hears of the draggable row it was pressed on, and what it
    /// put off at the press it does now. True with the row's message if it did something.
    /// </summary>
    public bool ListPointerUp(double now, out TMsg message)
    {
        message = default;
        int node = _heldRow;
        _heldRow = -1;
        if (node < 0
            || !_nodes[node].Alive
            || _nodes[node].Disabled
            || !IsListRow(node)
            || RowOf(node) != _heldRowNumber)
        {
            return false;
        }

        Now = now;
        LastCommands = 0;
        int list = _nodes[node].Parent;
        message = _clicks[node];
        return RowsAt(list)!.FireRowRelease(this, ControlOf(list), _heldRowNumber);
    }

    // A press on a row or one of its cells, which its list may take: it then has the focus, without a ring.
    // One that may be dragged from there says so.
    private bool PressRow(
        int node, int cell, KeyModifiers modifiers, int clicks, out TMsg message, bool drags = false)
    {
        int list = _nodes[node].Parent;
        int row = RowOf(node);
        message = _clicks[node];
        _pressingRow = true;
        bool taken = RowsAt(list)!.FireRowPress(
            this, ControlOf(list), row, cell, clicks, modifiers, drags);
        _pressingRow = false;
        if (taken)
        {
            FocusRow(list, row, quiet: true);
        }

        return taken;
    }

    /// <summary>
    /// Text typed with the focus on a list of rows that finds one by it (<c>RowsState.OnTyping</c>). True if the
    /// list used it.
    /// </summary>
    public bool RowsTyped(ReadOnlySpan<char> text, double now)
    {
        int list = text.IsEmpty ? -1 : TypingList();
        if (list < 0)
        {
            return false;
        }

        Now = now;
        LastCommands = 0;
        return RowsAt(list)!.FireTyping(this, ControlOf(list), text);
    }

    private int TypingList()
    {
        int list = FocusedList();
        return list >= 0 && !_nodes[list].Disabled && RowsAt(list)!.WantsTyping ? list : -1;
    }

    // The widest element at this place in the rows built.
    float IControlHost.WidestCell(int node, int place)
    {
        float widest = 0;
        int list = VirtualListIn(node);
        for (int row = list >= 0 ? _nodes[list].FirstChild : -1; row >= 0; row = _nodes[row].NextSibling)
        {
            if (_nodes[row].Alive && IsListRow(row) && CellAt(row, place) is >= 0 and int cell)
            {
                widest = MathF.Max(widest, NaturalWidth(cell));
            }
        }

        return widest;
    }

    // How wide an element would be to show all it holds on one line: its text or its children, and its padding.
    private float NaturalWidth(int index)
    {
        ref Node node = ref _nodes[index];
        bool row = node.Layout.Direction == Axis.Row;
        float content = 0;
        int flow = 0;
        for (int child = node.FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (!_nodes[child].Alive || _nodes[child].Layout.Absolute || _nodes[child].IsSpan)
            {
                continue;
            }

            float width = NaturalWidth(child) + _nodes[child].Layout.Margin.Horizontal;
            content = row ? content + width : MathF.Max(content, width);
            flow++;
        }

        if (row && flow > 1)
        {
            content += node.Layout.Gap * (flow - 1);
        }

        if (node.HasText && _nodes[index].TextLayout is { } text)
        {
            content = MathF.Max(content, _sender.RoundUp(text.MaxContentWidth));
        }

        Length fixedWidth = node.Layout.Width;
        if (node.FirstChild < 0 && !node.HasText && fixedWidth.Kind == SizeKind.Fixed)
        {
            content = fixedWidth.Value;   // an icon or a box of its own size
        }

        return content + node.Layout.Padding.Horizontal;
    }

    // Virtualised lists ---------------------------------------------------------------------------

    private void TopRowChanged(int list)
    {
        if (_nodes[list].HasMoved)
        {
            QueueMessage(_moves[list]);
        }
    }

    // Each list of rows hears how far down its rows on screen go, as laid out now.
    private void TellRowsShown()
    {
        foreach (KeyValuePair<long, int> entry in _virtualByPath)
        {
            int index = entry.Value;
            ref Node node = ref _nodes[index];
            if (!node.HasRect || RowsAt(index) is not { } rows)
            {
                continue;
            }

            // As much of the list as the panes round it show: none, for one as tall as its rows scrolled out of a
            // page's sight, which hears nothing until the page shows it.
            float shownBottom = _onScreen.ShownBottomOf(index);
            float top = node.Rect.Y + node.Layout.Padding.Top;
            if (shownBottom <= node.Rect.Y)
            {
                continue;
            }

            float stride = node.VRowHeight + node.Layout.Gap;
            float inside = MathF.Min(node.Rect.Height - node.Layout.Padding.Vertical, shownBottom - top);
            float viewport = MathF.Max(stride, inside);
            float offset = MathF.Max(0, node.ScrollY - node.Layout.Padding.Top);
            rows.FireRowsShown(this, ControlOf(index), (int)MathF.Ceiling((offset + viewport) / stride));
        }
    }

    VirtualWindow IVirtualWindows.WindowFor(long path, int count, float stride, float viewportGuess)
    {
        if (_virtualByPath.TryGetValue(path, out int node) && _nodes[node].HasRect)
        {
            return RowPlaces.WindowOf(ref _nodes[node], count, stride);
        }

        return new VirtualWindow(0, Math.Min(count, (int)MathF.Ceiling(viewportGuess / stride) * 2));
    }

    VirtualWindow IVirtualWindows.WindowFor(object control, int count, float stride, float viewportGuess)
    {
        foreach (KeyValuePair<long, int> entry in _virtualByPath)
        {
            if (ReferenceEquals(_tags[entry.Value], control) && _nodes[entry.Value].HasRect)
            {
                return RowPlaces.WindowOf(ref _nodes[entry.Value], count, stride);
            }
        }
        // Rows read before in a list that shows other rows now (another chat): the window where they were left.
        if (control is ListRows { Fresh: false, Count: > 0 } rows)
        {
            return RowPlaces.ReturnWindow(rows, viewportGuess);
        }

        return new VirtualWindow(0, Math.Min(count, (int)MathF.Ceiling(viewportGuess / stride) * 2));
    }

    /// <summary>
    /// True if a virtualised list needs a different window of rows than the last description gave it
    /// (scrolled across a page boundary, resized, or laid out for the first time): re-render.
    /// </summary>
    public bool VirtualWindowsStale
    {
        get
        {
            foreach (KeyValuePair<long, int> entry in _virtualByPath)
            {
                ref Node node = ref _nodes[entry.Value];
                if (!node.HasRect)
                {
                    continue;
                }

                VirtualWindow window = RowPlaces.WindowOf(ref node, node.VCount, node.VRowHeight + node.Layout.Gap);
                if (window.First != node.VFirst || window.End != node.VEnd)
                {
                    return true;
                }
            }

            return _sections.Stale || _fieldDrawing.Stale;
        }
    }

    /// <summary>Takes the presented scroll offsets of virtualised lists from the render thread's snapshot.</summary>
    public void SyncScrollOffsets(PresentationSnapshot snapshot)
    {
        // A held thumb owns its list's offset; the snapshot lags it (see ScrollbarPointerMove).
        foreach (KeyValuePair<long, int> entry in _virtualByPath)
        {
            int index = entry.Value;
            ref Node node = ref _nodes[index];
            // Until the render thread has the last shift, what it presents is from before it.
            if (node.VRows != null && snapshot.Frame < node.ShiftedUntil)
            {
                continue;
            }

            if (index == _scrollbars.Held || !snapshot.TryGetScrollOffset(index + 1, out Vector2 offset))
            {
                continue;
            }

            bool rested = node.ScrollY == offset.Y;
            node.ScrollY = offset.Y;
            if (node.VRows != null && node.HasRect && !node.VRows.Fresh && node.VRows.WantRow < 0)
            {
                if (rested)
                {
                    _listPlace.Rested(index);
                }

                _listPlace.Anchor(index);
            }
        }

        // A list scrolled within the rows it has (no new window, so no layout) hears which are shown here.
        TellRowsShown();
        foreach (int field in _fieldDrawing.ScrolledPast())
        {
            _nodes.MarkDirty(field);
        }

        foreach (int watcher in _scrollWatchers)
        {
            ref Node node = ref _nodes[watcher];
            if (!node.Alive || !snapshot.TryGetScrollOffset(watcher + 1, out Vector2 offset))
            {
                continue;
            }

            offset.Y += (float)node.VOrigin;
            if (offset != node.ReportedScroll)
            {
                node.ReportedScroll = offset;
                QueueMessage(_scrolled[watcher]);
            }
        }
    }

    /// <summary>Rows realised by the virtualised list with this visual id: [First, End).</summary>
    public VirtualWindow RealisedRows(int visualId)
    {
        int node = _nodes.OfVisual(visualId);
        return node >= 0 && _nodes[node].Virtual ? new VirtualWindow(_nodes[node].VFirst, _nodes[node].VEnd) : default;
    }
}
