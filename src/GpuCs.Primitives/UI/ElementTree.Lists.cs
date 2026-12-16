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

    private bool IsListContainer(int node) =>
        _nodes[node].Part is ControlPart.Tree or ControlPart.TableBody && _controls[node] != null;

    private bool IsListRow(int node) =>
        _nodes[node].Part is ControlPart.TreeRow or ControlPart.TableRow && _controls[node] != null;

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
        if (row < 0)
        {
            return -1;
        }

        for (int child = _nodes[list].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Alive && IsListRow(child) && _nodes[child].OptionIndex == row)
            {
                return child;
            }
        }

        return -1;
    }

    // The cell of a row that the keyboard is on, in a table that selects cells, or -1.
    private int ActiveCellOf(int row)
    {
        for (int child = _nodes[row].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Alive && _nodes[child].Part == ControlPart.ActiveCell)
            {
                return child;
            }
        }

        return -1;
    }

    // The cell of a row shown for a column, by its place in the order the columns are shown, or -1.
    private int CellOf(int row, TableState table, int column)
    {
        int place = table.ColumnOrder.IndexOf(column);
        for (int child = _nodes[row].FirstChild; child >= 0 && place >= 0; child = _nodes[child].NextSibling)
        {
            if (place-- == 0)
            {
                return child;
            }
        }

        return -1;
    }

    private int ListOf(int node)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (IsListContainer(node))
            {
                return node;
            }
        }

        return -1;
    }

    // After an update: a list holding the focus for a row that is realised again gives it to the row; and a focused
    // table row the app moved FocusRow from (a folder opened, its first row chosen) gives it to that row.
    private void RestoreListFocus()
    {
        if (_focused >= 0 && IsListRow(_focused))
        {
            int list = ListOf(_focused);
            if (list >= 0 && _controls[list] is TableState { FocusRow: >= 0 } table
                && table.FocusRow != _nodes[_focused].OptionIndex)
            {
                int was = _focused;
                int focusRow = RowNode(list, table.FocusRow);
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

        int row = RowNode(_focused, CurrentRow(_focused));
        if (row < 0)
        {
            return;
        }

        _focused = row;
        _semanticChanges++;
        SyncPaint(row, interaction: false);
    }

    // The cell the ring went round last, in a table that selects cells.
    private int _ringedCell = -1;

    // After an update, in a table that selects cells: a key focuses a row before the render that chooses its cell, so
    // the row took the ring meanwhile; once the row has its cell, the ring is repainted onto it.
    private void RingChosenCell()
    {
        bool cells = _focused >= 0
            && _nodes[_focused].Part == ControlPart.TableRow
            && _controls[_focused] is TableState { CellSelection: true };
        int cell = cells ? ActiveCellOf(_focused) : -1;
        if (cell == _ringedCell)
        {
            return;
        }

        _ringedCell = cell;
        if (cells)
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
        Send(CompositorCommand.Reveal(list + 1, withMargin, _now, centred));
    }

    /// <summary>
    /// A left press on a tree or table: selects the row under it (Ctrl and Shift as in a file manager; a double click
    /// activates), or opens or closes a tree row by its chevron. Returns true with the list's message if it took the
    /// press.
    /// </summary>
    public bool ListPointerDown(int hitVisualId, KeyModifiers modifiers, int clicks, double now, out TMsg message)
    {
        message = default;
        int node = NodeOf(hitVisualId);
        int chevron = -1;
        int cell = -1;
        for (; node >= 0; cell = node, node = _nodes[node].Parent)
        {
            if (_nodes[node].Disabled)
            {
                return false;
            }

            if (_nodes[node].Part == ControlPart.TreeChevron)
            {
                chevron = node;
            }

            if (IsListRow(node))
            {
                break;
            }

            if (_nodes[node].HasClick || _editors[node] != null || IsInputControl(node) || _nodes[node].Overlay)
            {
                return false; // a control in a row
            }
        }

        if (node < 0 || _controls[node] is TableState { Selectable: false })
        {
            return false;
        }

        _now = now;
        LastCommands = 0;
        PressRow(node, chevron >= 0, modifiers, clicks, out message, cell);
        return true;
    }

    // A press on a row (or its chevron, or one of its cells): selects, toggles or activates, and focuses the row
    // without a ring.
    private void PressRow(int node, bool chevron, KeyModifiers modifiers, int clicks, out TMsg message, int cell = -1)
    {
        int list = _nodes[node].Parent;
        int row = _nodes[node].OptionIndex;
        message = _clicks[node];
        if (_controls[node] is TreeState tree)
        {
            TreeRow treeRow = (uint)row < (uint)tree.Count ? tree.Rows[row] : default;
            if (chevron && treeRow.HasChildren)
            {
                tree.Ask(treeRow.Expanded ? TreeAction.Collapse : TreeAction.Expand, row);
            }
            else if (tree.OpenOnClick && treeRow.HasChildren)
            {
                tree.Selected = row;
                tree.Ask(treeRow.Expanded ? TreeAction.Collapse : TreeAction.Expand, row); // every click, however quick
            }
            else
            {
                tree.Selected = row;
                // The second click of a run activates; a third is a click again, not a second activation undoing it.
                tree.Ask(clicks == 2 ? TreeAction.Activate : TreeAction.Select, row);
            }
        }
        else if (_controls[node] is TableState table)
        {
            if (table.CellSelection)
            {
                // One cell, so one row: Ctrl and Shift add none.
                modifiers = KeyModifiers.None;
                table.FocusColumn = cell >= 0 ? ColumnOfCell(node, table, cell) : table.FocusColumn;
            }

            bool ctrl = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
            bool shift = (modifiers & KeyModifiers.Shift) != 0;
            bool second = clicks == 2; // its first click did the selecting; this one opens the row
            if (shift && table.Anchor >= 0)
            {
                table.SelectRange(table.Anchor, row, add: ctrl);
            }
            else if (ctrl)
            {
                if (!second)
                {
                    table.Select(row, !table.IsSelected(row));
                }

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
            table.Ask(second ? TableAction.Activate : TableAction.Select, row);
        }

        FocusRow(list, row, quiet: true);
    }

    // The column a row's cell is shown for: the cells are in the order the columns are shown.
    private int ColumnOfCell(int row, TableState table, int cell)
    {
        int place = 0;
        for (int child = _nodes[row].FirstChild; child >= 0 && child != cell; child = _nodes[child].NextSibling)
        {
            place++;
        }

        ReadOnlySpan<int> order = table.ColumnOrder;
        return place < order.Length ? order[place] : table.FocusColumn;
    }

    /// <summary>
    /// Keys on a focused tree or table (see <see cref="Ui{TMsg}.TreeView"/> and <see cref="Ui{TMsg}.Table"/>). Returns
    /// true if a list took the key; <paramref name="send"/> and its message when the app should hear about it.
    /// </summary>
    public bool ListKey(int key, KeyModifiers modifiers, double now, out bool send, out TMsg message)
    {
        send = false;
        message = default;
        if (_focused < 0)
        {
            return false;
        }

        int list = -1;
        if (IsListContainer(_focused))
        {
            list = _focused;
        }
        else if (IsListRow(_focused))
        {
            list = _nodes[_focused].Parent;
        }

        if (list < 0
            || !IsListContainer(list)
            || (modifiers & KeyModifiers.Alt) != 0
            || _controls[list] is TableState { Selectable: false })
        {
            return false;
        }

        _now = now;
        LastCommands = 0;
        message = _clicks[list];
        int count = RowCount(list);
        int current = IsListRow(_focused) ? _nodes[_focused].OptionIndex : CurrentRow(list);
        float view = _nodes[list].Rect.Height - _nodes[list].Layout.Padding.Vertical;
        int page = Math.Max(1, (int)(view / MathF.Max(1, _nodes[list].VRowHeight + _nodes[list].Layout.Gap)) - 1);
        int target;
        switch (key)
        {
            case Keys.Up:
                target = current < 0 ? count - 1 : current - 1;
                break;
            case Keys.Down:
                target = current + 1;
                break;
            case Keys.Home:
                target = 0;
                break;
            case Keys.End:
                target = count - 1;
                break;
            case Keys.PageUp:
                target = current - page;
                break;
            case Keys.PageDown:
                target = current < 0 ? page : current + page;
                break;
            default:
                return _controls[list] is TreeState tree ? TreeKey(list, tree, key, modifiers, ref send)
                    : _controls[list] is TableState table && TableKey(list, table, key, modifiers, ref send);
        }

        if (count == 0 || (modifiers & KeyModifiers.Ctrl) != 0 && _controls[list] is TreeState)
        {
            return count == 0;
        }

        target = Math.Clamp(target, 0, count - 1);
        if (_controls[list] is TreeState treeState)
        {
            send = treeState.Selected != target;
            treeState.Selected = target;
            treeState.Ask(TreeAction.Select, target);
        }
        else if (_controls[list] is TableState table)
        {
            if (table.CellSelection)
            {
                modifiers = KeyModifiers.None;
                table.FocusColumn = table.FocusColumn >= 0 ? table.FocusColumn : table.FirstShownColumn;
            }

            bool ctrl = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
            bool shift = (modifiers & KeyModifiers.Shift) != 0;
            if (shift)
            {
                if (table.Anchor < 0)
                {
                    table.Anchor = Math.Max(0, current);
                }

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
        HoldHover(list);
        return true;
    }

    private bool TreeKey(int list, TreeState tree, int key, KeyModifiers modifiers, ref bool send)
    {
        int current = IsListRow(_focused) ? _nodes[_focused].OptionIndex : tree.Selected;
        bool valid = (uint)current < (uint)tree.Count;
        TreeRow row = valid ? tree.Rows[current] : default;
        switch (key)
        {
            case Keys.Right when valid:
                if (row.HasChildren && !row.Expanded)
                {
                    tree.Ask(TreeAction.Expand, current);
                    send = true;
                }
                else if (row.HasChildren && current + 1 < tree.Count && tree.Rows[current + 1].Depth > row.Depth)
                {
                    SelectTreeRow(list, tree, current + 1);
                    send = true;
                }

                return true;
            case Keys.Left when valid:
                if (row.HasChildren && row.Expanded)
                {
                    tree.Ask(TreeAction.Collapse, current);
                    send = true;
                    return true;
                }

                for (int above = current - 1; above >= 0; above--)
                {
                    if (tree.Rows[above].Depth < row.Depth)
                    {
                        SelectTreeRow(list, tree, above);
                        send = true;
                        break;
                    }
                }

                return true;
            case Keys.Enter or Keys.KeypadEnter when valid:
                tree.Ask(TreeAction.Activate, current);
                send = true;
                return true;
            case Keys.Space when valid:
                return true;
        }

        if ((modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0
            || key <= Keys.Space
            || key >= 0x7F
            || tree.Count == 0)
        {
            return false;
        }
        // Typing finds the next row whose label starts with what was typed (a pause of a second starts over).
        char letter = char.ToLowerInvariant((char)key);
        if (_now - tree.TypedAt > 1 || tree.TypedLength == tree.Typed.Length)
        {
            tree.TypedLength = 0;
        }

        tree.TypedAt = _now;
        tree.Typed[tree.TypedLength++] = letter;
        ReadOnlySpan<char> typed = tree.Typed.AsSpan(0, tree.TypedLength);
        bool repeat = typed.Length > 1 && typed.IndexOfAnyExcept(typed[0]) < 0; // "aaa" cycles through the a's
        int start = repeat || typed.Length == 1 ? current + 1 : Math.Max(0, current);
        for (int offset = 0; offset < tree.Count; offset++)
        {
            int candidate = (start + offset) % tree.Count;
            ReadOnlySpan<char> prefix = repeat ? typed[..1] : typed;
            if (tree.Rows[candidate].Label.AsSpan().StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                if (candidate != current)
                {
                    SelectTreeRow(list, tree, candidate);
                    send = true;
                }

                break;
            }
        }

        return true;
    }

    private void SelectTreeRow(int list, TreeState tree, int row)
    {
        tree.Selected = row;
        tree.Ask(TreeAction.Select, row);
        FocusRow(list, row, quiet: false);
    }

    // The table with type-ahead the keyboard is on (the table or one of its rows focused), or -1.
    private int TypeAheadList()
    {
        if (_focused < 0 || _focused >= _highWater || !_nodes[_focused].Alive)
        {
            return -1;
        }

        int list = IsListContainer(_focused) ? _focused
            : IsListRow(_focused) ? _nodes[_focused].Parent
            : -1;
        bool takes = list >= 0
            && !_nodes[list].Disabled
            && _controls[list] is TableState { TypeAhead: not null, Selectable: true };
        return takes ? list : -1;
    }

    /// <summary>
    /// Text typed on a table with <see cref="TableState.TypeAhead"/>: selects the row whose name starts with what was
    /// typed, focuses it and scrolls it into view, and shows the bubble. True if a table took it; the message, the
    /// table's, when a row was chosen.
    /// </summary>
    public bool TableTyped(ReadOnlySpan<char> text, double now, out bool send, out TMsg message)
    {
        send = false;
        message = default;
        int list = TypeAheadList();
        if (list < 0 || text.IsEmpty || _controls[list] is not TableState table)
        {
            return false;
        }

        // A space starts no name: it's the key that selects the focused row.
        if (text.IsWhiteSpace() && !table.TypingAhead(now))
        {
            return false;
        }

        _now = now;
        _renderRequested = true; // the bubble shows what was typed
        int found = table.TypeAheadMatch(text, now);
        if (found < 0)
        {
            return true;
        }

        message = _clicks[list];
        send = true;
        table.ClearSelection();
        table.Select(found);
        table.Anchor = found;
        table.FocusRow = found;
        table.Ask(TableAction.Select, found);
        FocusRow(list, found, quiet: false, centred: true);
        return true;
    }

    /// <summary>When the type-ahead bubble on the focused table goes, or +inf.</summary>
    public double TypeAheadTimerDue
    {
        get
        {
            int list = TypeAheadList();
            return list >= 0 && _controls[list] is TableState { TypedShown: true } table
                ? table.TypedAt + TableState.TypeAheadSeconds
                : double.PositiveInfinity;
        }
    }

    /// <summary>Hides the type-ahead bubble a second after the last letter.</summary>
    public void TypeAheadTimer(double now)
    {
        int list = TypeAheadList();
        if (list >= 0 && _controls[list] is TableState { TypedShown: true } table && !table.TypingAhead(now))
        {
            table.TypedShown = false;
            _renderRequested = true;
        }
    }

    private bool TableKey(int list, TableState table, int key, KeyModifiers modifiers, ref bool send)
    {
        bool ctrl = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        int row = IsListRow(_focused) ? _nodes[_focused].OptionIndex : table.FocusRow;
        switch (key)
        {
            case Keys.Left or Keys.Right when table.CellSelection && table.Columns.Length > 0 && table.Count > 0:
                MoveCell(list, table, row, key == Keys.Left ? -1 : 1);
                send = true;
                return true;
            case Keys.A when ctrl && table.CellSelection:
                return true; // one cell is chosen at a time
            case Keys.A when ctrl:
                table.SelectAll();
                table.Ask(TableAction.Select, row);
                send = true;
                return true;
            case Keys.Space when (uint)row < (uint)table.Count && !table.TypingAhead(_now):
                // One cell is chosen at a time, and its row with it: Space chooses it again rather than taking it off.
                bool toggles = !table.CellSelection && (ctrl || table.SpaceToggles);
                if (toggles)
                {
                    table.Select(row, !table.IsSelected(row));
                }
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

    // Left or Right in a table that selects cells: the cell beside, in the order the columns are shown, scrolled into
    // view; its row is chosen if none was.
    private void MoveCell(int list, TableState table, int row, int places)
    {
        row = Math.Clamp(row, 0, table.Count - 1);
        table.FocusColumn = table.FocusColumn >= 0
            ? table.ColumnBeside(table.FocusColumn, places)
            : table.FirstShownColumn;
        table.ClearSelection();
        table.Select(row);
        table.Anchor = row;
        table.FocusRow = row;
        table.Ask(TableAction.Select, row);
        FocusRow(list, row, quiet: false);
        int node = RowNode(list, row);
        int cell = node >= 0 ? CellOf(node, table, table.FocusColumn) : -1;
        if (cell >= 0)
        {
            RevealInScroller(cell);
        }
    }

    // Before a click's message: the control round it hears which part it was, and a sortable column's title sorts by
    // it, or the other way if it is the sorted one.
    private void PrepareClick(int node, bool byKey)
    {
        ClickControlPart(node, byKey);
        if (_nodes[node].Part != ControlPart.Header || _controls[node] is not TableState table)
        {
            return;
        }

        int column = _nodes[node].OptionIndex;
        if (table.SortColumn == column)
        {
            table.SortDescending = !table.SortDescending;
        }
        else
        {
            table.SortColumn = column;
            table.SortDescending = false;
        }

        table.Ask(TableAction.Sort, column);
    }

    /// <summary>
    /// The second press of a double click on a table's column edge: the column fits what it shows, its title and its
    /// cells in the rows on screen, or with <see cref="EdgeDoubleClick.Reset"/> takes back the width it was made with,
    /// as <see cref="TableAction.Resize"/>. True if the press was on an edge;
    /// <paramref name="changed"/> and its message if the width was another.
    /// </summary>
    public bool ColumnEdgeDoubleClick(int hitVisualId, out bool changed, out TMsg message)
    {
        changed = false;
        message = default;
        int node = HandleAbove(NodeOf(hitVisualId));
        if (node < 0 || _nodes[node].Part != ControlPart.ColumnEdge || _controls[node] is not TableState table)
        {
            return false;
        }

        int column = _nodes[node].OptionIndex;
        if ((uint)column >= (uint)table.Widths.Length)
        {
            return false;
        }

        float wanted = table.EdgeDoubleClick == EdgeDoubleClick.Reset
            ? table.Columns[column].Width
            : FitColumn(node, table, column);
        float width = MathF.Max(table.Columns[column].MinWidth, wanted);
        if (width != table.Widths[column])
        {
            table.Widths[column] = width;
            table.Ask(TableAction.Resize, column);
            message = _clicks[node];
            changed = true;
        }

        return true;
    }

    // The widest a column's title or its cells in the rows built ask for, up to MaxFitWidth.
    private float FitColumn(int edge, TableState table, int column)
    {
        const float MaxFitWidth = 1000;
        int title = _nodes[edge].Parent;
        float widest = NaturalWidth(title);
        int place = table.ShownOrder.IndexOf(column);
        int titles = _nodes[title].Parent;
        int header = titles >= 0 ? _nodes[titles].Parent : -1;
        int tableNode = header >= 0 ? _nodes[header].Parent : -1;
        for (int part = tableNode >= 0 ? _nodes[tableNode].FirstChild : -1;
             part >= 0;
             part = _nodes[part].NextSibling)
        {
            if (_nodes[part].Part == ControlPart.TableBody)
            {
                widest = MathF.Max(widest, WidestCell(part, place, depth: 0));
            }
        }

        return MathF.Ceiling(MathF.Min(widest, MaxFitWidth));
    }

    // The widest cell at this place in the rows under a table's body (a virtual list may hold them a level down).
    private float WidestCell(int parent, int place, int depth)
    {
        float widest = 0;
        for (int child = _nodes[parent].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (!_nodes[child].Alive)
            {
                continue;
            }

            if (_nodes[child].Part != ControlPart.TableRow)
            {
                if (depth < 2)
                {
                    widest = MathF.Max(widest, WidestCell(child, place, depth + 1));
                }

                continue;
            }

            int cell = _nodes[child].FirstChild;
            for (int skip = 0; skip < place && cell >= 0; skip++)
            {
                cell = _nodes[cell].NextSibling;
            }

            if (cell >= 0)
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

        if (node.HasText && _texts[index] is { } text)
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

    // A held column edge: the column's right edge follows the pointer.
    private bool DragColumnEdge(int node, float x, bool press)
    {
        if (_controls[node] is not TableState table)
        {
            return false;
        }

        int column = _nodes[node].OptionIndex;
        if ((uint)column >= (uint)table.Widths.Length)
        {
            return false;
        }

        if (press)
        {
            // From the width and the pointer at the press: a column whose left edge moves as it widens (one left of
            // it grows to fill the table) would otherwise measure from a further edge each move and run away.
            int cell = _nodes[node].Parent;
            RectF box = Snapshot != null && Snapshot.TryGetBounds(cell + 1, out RectF presented)
                ? presented
                : _nodes[cell].SentRect;
            _edgePressX = x;
            _edgePressWidth = box.Width;
            return false;
        }

        float width = MathF.Round(MathF.Max(table.Columns[column].MinWidth, _edgePressWidth + x - _edgePressX));
        if (width == table.Widths[column])
        {
            return false;
        }

        table.Widths[column] = width;
        table.Ask(TableAction.Resize, column);
        return true;
    }

    private float _edgePressX; // where the pointer pressed a column's edge
    private float _edgePressWidth; // and the column's width then
}
