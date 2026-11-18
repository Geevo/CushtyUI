using GpuCs.Compositing;
using GpuCs.Platform;

namespace GpuCs.UI;

// Trees and tables: rows are one Tab stop over the app's data. Moving past the realised rows reveals the target row
// and focuses it once the next description realises it; while the focused row is scrolled out of the window, the
// list itself holds the focus (drawing no ring) and gives it back when the row returns.
public sealed partial class ElementTree<TMsg>
{
    private bool _quietFocus; // focus a press put on a row: no ring until a key moves it
    private bool _pressFocus; // focus a press put on a control (QuietFocus): it doesn't hold its row's ShowOnHover elements open

    private bool IsListContainer(int n) => _nodes[n].Part is ControlPart.Tree or ControlPart.TableBody && _controls[n] != null;

    private bool IsListRow(int n) => _nodes[n].Part is ControlPart.TreeRow or ControlPart.TableRow && _controls[n] != null;

    // The row the keyboard is on in a list: the tree's selection, the table's focus row.
    private int CurrentRow(int list) => _controls[list] switch
    {
        TreeState tree => tree.Selected,
        TableState table => table.FocusRow,
        _ => -1,
    };

    private int RowCount(int list) => _controls[list] switch
    {
        TreeState tree => tree.Count,
        TableState table => table.Count,
        _ => 0,
    };

    // The realised element of a list's row, or -1.
    private int RowNode(int list, int row)
    {
        if (row < 0) return -1;
        for (int c = _nodes[list].FirstChild; c >= 0; c = _nodes[c].NextSibling)
            if (_nodes[c].Alive && IsListRow(c) && _nodes[c].OptionIndex == row) return c;
        return -1;
    }

    private int ListOf(int n)
    {
        for (; n >= 0; n = _nodes[n].Parent)
            if (IsListContainer(n)) return n;
        return -1;
    }

    // After an update: a list holding the focus for a row that is realised again gives it to the row.
    private void RestoreListFocus()
    {
        if (_focused < 0 || !IsListContainer(_focused)) return;
        int row = RowNode(_focused, CurrentRow(_focused));
        if (row < 0) return;
        _focused = row;
        _semanticChanges++;
        SyncPaint(row, interaction: false);
    }

    // Moves the keyboard to a row: focuses it if realised (revealing it), else reveals where it will be and lets the
    // list hold the focus until the row comes.
    private void FocusRow(int list, int row, bool quiet)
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
            RevealInScroller(node);
            return;
        }
        SetFocus(list);
        const float Margin = 8;
        RectF slot = RowRect(list, row);
        Send(CompositorCommand.Reveal(list + 1, new RectF(slot.X, slot.Y - Margin, slot.Width, slot.Height + 2 * Margin), _now));
    }

    /// <summary>
    /// A left press on a tree or table: selects the row under it (Ctrl and Shift as in a file manager; a double click
    /// activates), or opens or closes a tree row by its chevron. Returns true with the list's message if it took the
    /// press.
    /// </summary>
    public bool ListPointerDown(int hitVisualId, KeyModifiers modifiers, int clicks, double now, out TMsg message)
    {
        message = default;
        int n = NodeOf(hitVisualId);
        int chevron = -1;
        for (; n >= 0; n = _nodes[n].Parent)
        {
            if (_nodes[n].Disabled) return false;
            if (_nodes[n].Part == ControlPart.TreeChevron) chevron = n;
            if (IsListRow(n)) break;
            if (_nodes[n].HasClick || _editors[n] != null || IsInputControl(n) || _nodes[n].Overlay) return false; // a control in a row
        }
        if (n < 0 || _controls[n] is TableState { Selectable: false }) return false;
        _now = now;
        LastCommands = 0;
        PressRow(n, chevron >= 0, modifiers, clicks, out message);
        return true;
    }

    // A press on a row (or its chevron): selects, toggles or activates, and focuses the row without a ring.
    private void PressRow(int n, bool chevron, KeyModifiers modifiers, int clicks, out TMsg message)
    {
        int list = _nodes[n].Parent, row = _nodes[n].OptionIndex;
        message = _clicks[n];
        if (_controls[n] is TreeState tree)
        {
            TreeRow r = (uint)row < (uint)tree.Count ? tree.Rows[row] : default;
            if (chevron && r.HasChildren) tree.Ask(r.Expanded ? TreeAction.Collapse : TreeAction.Expand, row);
            else if (tree.OpenOnClick && r.HasChildren)
            {
                tree.Selected = row;
                tree.Ask(r.Expanded ? TreeAction.Collapse : TreeAction.Expand, row); // every click, however quick
            }
            else
            {
                tree.Selected = row;
                // The second click of a run activates; a third is a click again, not a second activation undoing it.
                tree.Ask(clicks == 2 ? TreeAction.Activate : TreeAction.Select, row);
            }
        }
        else if (_controls[n] is TableState table)
        {
            bool ctrl = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0, shift = (modifiers & KeyModifiers.Shift) != 0;
            if (shift && table.Anchor >= 0) table.SelectRange(table.Anchor, row);
            else if (ctrl)
            {
                table.Select(row, !table.IsSelected(row));
                table.Anchor = row;
            }
            else
            {
                if (!(clicks >= 2 && table.IsSelected(row))) // a double click keeps a range it lands in
                {
                    table.ClearSelection();
                    table.Select(row);
                }
                table.Anchor = row;
            }
            table.FocusRow = row;
            table.Ask(clicks == 2 && !ctrl && !shift ? TableAction.Activate : TableAction.Select, row);
        }
        FocusRow(list, row, quiet: true);
    }

    /// <summary>
    /// Keys on a focused tree or table (see <see cref="Ui{TMsg}.TreeView"/> and <see cref="Ui{TMsg}.Table"/>). Returns
    /// true if a list took the key; <paramref name="send"/> and its message when the app should hear about it.
    /// </summary>
    public bool ListKey(int key, KeyModifiers modifiers, double now, out bool send, out TMsg message)
    {
        send = false;
        message = default;
        if (_focused < 0) return false;
        int list = IsListContainer(_focused) ? _focused : IsListRow(_focused) ? _nodes[_focused].Parent : -1;
        if (list < 0 || !IsListContainer(list) || (modifiers & KeyModifiers.Alt) != 0 || _controls[list] is TableState { Selectable: false }) return false;
        _now = now;
        LastCommands = 0;
        message = _clicks[list];
        int count = RowCount(list), current = IsListRow(_focused) ? _nodes[_focused].OptionIndex : CurrentRow(list);
        float view = _nodes[list].Rect.Height - _nodes[list].Layout.Padding.Vertical;
        int page = Math.Max(1, (int)(view / MathF.Max(1, _nodes[list].VRowHeight + _nodes[list].Layout.Gap)) - 1);
        int target;
        switch (key)
        {
            case Keys.Up: target = current < 0 ? count - 1 : current - 1; break;
            case Keys.Down: target = current + 1; break;
            case Keys.Home: target = 0; break;
            case Keys.End: target = count - 1; break;
            case Keys.PageUp: target = current - page; break;
            case Keys.PageDown: target = current < 0 ? page : current + page; break;
            default:
                return _controls[list] is TreeState tree ? TreeKey(list, tree, key, modifiers, ref send)
                    : _controls[list] is TableState table && TableKey(list, table, key, modifiers, ref send);
        }
        if (count == 0 || (modifiers & KeyModifiers.Ctrl) != 0 && _controls[list] is TreeState) return count == 0;
        target = Math.Clamp(target, 0, count - 1);
        if (_controls[list] is TreeState t)
        {
            send = t.Selected != target;
            t.Selected = target;
            t.Ask(TreeAction.Select, target);
        }
        else if (_controls[list] is TableState table)
        {
            bool ctrl = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0, shift = (modifiers & KeyModifiers.Shift) != 0;
            if (shift)
            {
                if (table.Anchor < 0) table.Anchor = Math.Max(0, current);
                table.SelectRange(table.Anchor, target);
            }
            else if (!ctrl)
            {
                table.ClearSelection();
                table.Select(target);
                table.Anchor = target;
            }
            send = true;
            table.FocusRow = target;
            table.Ask(TableAction.Select, target);
        }
        FocusRow(list, target, quiet: false);
        return true;
    }

    private bool TreeKey(int list, TreeState tree, int key, KeyModifiers modifiers, ref bool send)
    {
        int i = IsListRow(_focused) ? _nodes[_focused].OptionIndex : tree.Selected;
        bool valid = (uint)i < (uint)tree.Count;
        TreeRow row = valid ? tree.Rows[i] : default;
        switch (key)
        {
            case Keys.Right when valid:
                if (row.HasChildren && !row.Expanded) { tree.Ask(TreeAction.Expand, i); send = true; }
                else if (row.HasChildren && i + 1 < tree.Count && tree.Rows[i + 1].Depth > row.Depth) { SelectTreeRow(list, tree, i + 1); send = true; }
                return true;
            case Keys.Left when valid:
                if (row.HasChildren && row.Expanded) { tree.Ask(TreeAction.Collapse, i); send = true; return true; }
                for (int p = i - 1; p >= 0; p--)
                    if (tree.Rows[p].Depth < row.Depth) { SelectTreeRow(list, tree, p); send = true; break; }
                return true;
            case Keys.Enter or Keys.KeypadEnter when valid:
                tree.Ask(TreeAction.Activate, i);
                send = true;
                return true;
            case Keys.Space when valid:
                return true;
        }
        if ((modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0 || key <= Keys.Space || key >= 0x7F || tree.Count == 0) return false;
        // Typing finds the next row whose label starts with what was typed (a pause of a second starts over).
        char c = char.ToLowerInvariant((char)key);
        if (_now - tree.TypedAt > 1 || tree.TypedLength == tree.Typed.Length) tree.TypedLength = 0;
        tree.TypedAt = _now;
        tree.Typed[tree.TypedLength++] = c;
        ReadOnlySpan<char> typed = tree.Typed.AsSpan(0, tree.TypedLength);
        bool repeat = typed.Length > 1 && typed.IndexOfAnyExcept(typed[0]) < 0; // "aaa" cycles through the a's
        int start = repeat || typed.Length == 1 ? i + 1 : Math.Max(0, i);
        for (int k = 0; k < tree.Count; k++)
        {
            int r = (start + k) % tree.Count;
            if (tree.Rows[r].Label.AsSpan().StartsWith(repeat ? typed[..1] : typed, StringComparison.OrdinalIgnoreCase))
            {
                if (r != i) { SelectTreeRow(list, tree, r); send = true; }
                break;
            }
        }
        return true;
    }

    private void SelectTreeRow(int list, TreeState tree, int r)
    {
        tree.Selected = r;
        tree.Ask(TreeAction.Select, r);
        FocusRow(list, r, quiet: false);
    }

    private bool TableKey(int list, TableState table, int key, KeyModifiers modifiers, ref bool send)
    {
        bool ctrl = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        int row = IsListRow(_focused) ? _nodes[_focused].OptionIndex : table.FocusRow;
        switch (key)
        {
            case Keys.A when ctrl:
                table.SelectAll();
                table.Ask(TableAction.Select, row);
                send = true;
                return true;
            case Keys.Space when (uint)row < (uint)table.Count:
                if (ctrl) table.Select(row, !table.IsSelected(row));
                else
                {
                    table.ClearSelection();
                    table.Select(row);
                }
                table.Anchor = row;
                table.Ask(TableAction.Select, row);
                send = true;
                return true;
            case Keys.Enter or Keys.KeypadEnter when (uint)row < (uint)table.Count:
                table.Ask(TableAction.Activate, row);
                send = true;
                return true;
        }
        return false;
    }

    // A click on a sortable column title: sort by it, or the other way if it is the sorted one.
    private void PrepareHeaderClick(int n)
    {
        PrepareToastClick(n);
        if (_nodes[n].Part != ControlPart.Header || _controls[n] is not TableState table) return;
        int column = _nodes[n].OptionIndex;
        if (table.SortColumn == column) table.SortDescending = !table.SortDescending;
        else
        {
            table.SortColumn = column;
            table.SortDescending = false;
        }
        table.Ask(TableAction.Sort, column);
    }

    // A held column edge: the column's right edge follows the pointer.
    private bool DragColumnEdge(int n, float x, RectF edge, bool press)
    {
        if (_controls[n] is not TableState table) return false;
        int column = _nodes[n].OptionIndex;
        if ((uint)column >= (uint)table.Widths.Length) return false;
        float right = edge.X + edge.Width;
        if (press)
        {
            _edgeGrab = x - right;
            return false;
        }
        int cell = _nodes[n].Parent;
        RectF box = Snapshot != null && Snapshot.TryGetBounds(cell + 1, out RectF presented) ? presented : _nodes[cell].SentRect;
        float width = MathF.Round(MathF.Max(table.Columns[column].MinWidth, x - _edgeGrab - box.X));
        if (width == table.Widths[column]) return false;
        table.Widths[column] = width;
        table.Ask(TableAction.Resize, column);
        return true;
    }

    private float _edgeGrab;
}
