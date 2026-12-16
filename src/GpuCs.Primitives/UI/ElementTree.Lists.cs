using GpuCs.Compositing;
using GpuCs.Platform;

namespace GpuCs.UI;

// Trees and tables: rows are one Tab stop over the app's data. Moving past the realised rows reveals the target row
// and focuses it once the next description realises it; while the focused row is scrolled out of the window, the
// list itself holds the focus (drawing no ring) and gives it back when the row returns.
public sealed partial class ElementTree<TMsg>
{
    private bool _quietFocus; // focus a press put on a row: no ring until a key moves it
    // Focus a press put on a control (QuietFocus): it doesn't hold its row's ShowOnHover elements open.
    private bool _pressFocus;

    // Focus moved to a row by a press on it, not by a key.
    private bool _pressingRow;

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

    // A row is made right in its list, and has its number.
    private bool IsListRow(int node) =>
        _nodes[node].HasInput
            && _inputs[node].ClickPart != null
            && _nodes[node].Parent is >= 0 and int list
            && IsListContainer(list);

    // The list of rows the focus is on, on one of its rows and not a control in one, or -1.
    private int FocusedList()
    {
        if (_focused < 0 || _focused >= _nodes.HighWater || !_nodes[_focused].Alive)
        {
            return -1;
        }

        if (IsListContainer(_focused))
        {
            return _focused;
        }

        return IsListRow(_focused) ? _nodes[_focused].Parent : -1;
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
        if (_focused >= 0 && IsListRow(_focused))
        {
            int list = _nodes[_focused].Parent;
            int current = RowsAt(list)!.RowNow;
            if (current >= 0 && current != RowOf(_focused))
            {
                int was = _focused;
                int focusRow = RowNode(list, current);
                _focused = focusRow >= 0 ? focusRow : list; // the list holds it until the row is realised
                _semanticChanges++;
                SyncPaint(was, interaction: false);
                if (focusRow >= 0)
                {
                    SyncPaint(focusRow, interaction: false);
                }
            }

            return;
        }

        if (_focused < 0 || !IsListContainer(_focused))
        {
            return;
        }

        int row = RowNode(_focused, RowsAt(_focused)!.RowNow);
        if (row < 0)
        {
            return;
        }

        _focused = row;
        _semanticChanges++;
        SyncPaint(row, interaction: false);
    }

    // The cell the ring went round last, in a list whose rows have one that shows it for them.
    private int _ringedCell = -1;

    // After an update: a key focuses a row before the render that says which of its cells shows the ring, so the row
    // took the ring meanwhile; once it has its cell, the ring is repainted onto it.
    private void RingChosenCell()
    {
        int cell = _focused >= 0 && IsListRow(_focused) ? RingCellOf(_focused) : -1;
        if (cell == _ringedCell)
        {
            return;
        }

        _ringedCell = cell;
        if (_focused >= 0)
        {
            SyncPaint(_focused, interaction: false);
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
            bool was = _focused == node && _quietFocus;
            SetFocus(node);
            if (_focused == node && (quiet || was))
            {
                _quietFocus = quiet;
                SyncPaint(node, interaction: true);
            }

            RevealInScroller(node, centred);
            return;
        }

        SetFocus(list);
        const float Margin = 8;
        RectF slot = RowRect(list, row);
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
        int node = _nodes.OfVisual(hitVisualId);
        int cell = -1;
        for (; node >= 0; cell = node, node = _nodes[node].Parent)
        {
            if (_nodes[node].Disabled)
            {
                return false;
            }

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
        return PressRow(node, PlaceInRow(node, cell), modifiers, clicks, out message);
    }

    // A press on a row or one of its cells, which its list may take: it then has the focus, without a ring.
    private bool PressRow(int node, int cell, KeyModifiers modifiers, int clicks, out TMsg message)
    {
        int list = _nodes[node].Parent;
        int row = RowOf(node);
        message = _clicks[node];
        _pressingRow = true;
        bool taken = RowsAt(list)!.FireRowPress(this, ControlOf(list), row, cell, clicks, modifiers);
        _pressingRow = false;
        if (taken)
        {
            FocusRow(list, row, quiet: true);
        }

        return taken;
    }

    /// <summary>
    /// Text typed with the focus on a list of rows that finds one by it (<see cref="RowsState.OnTyping"/>). True if the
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
            content = MathF.Max(content, MathF.Ceiling(text.MaxContentWidth * PixelScale) / PixelScale);
        }

        Length fixedWidth = node.Layout.Width;
        if (node.FirstChild < 0 && !node.HasText && fixedWidth.Kind == SizeKind.Fixed)
        {
            content = fixedWidth.Value;   // an icon or a box of its own size
        }

        return content + node.Layout.Padding.Horizontal;
    }
}
