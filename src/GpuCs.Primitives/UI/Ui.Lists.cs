using System.Runtime.CompilerServices;
using GpuCs.Imaging;
using GpuCs.Text;

namespace GpuCs.UI;

// Trees and tables: virtualised rows over the app's data, with the keys and selection the element tree runs.
public sealed partial class Ui<TMsg>
{
    /// <summary>
    /// Height of a <see cref="TreeView"/> or <see cref="Table"/> row, and of a table's header, in logical px.
    /// </summary>
    public const float ListRowHeight = 28;

    private const float TreeIndent = 16;

    private const string ColumnEdgeTip = "Drag to resize; double-click to fit";
    private const string ColumnEdgeResetTip = "Drag to resize; double-click to reset";

    private static readonly VectorPath ChevronRightIcon =
        VectorPath.Parse("M10 7l5 5-5 5").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath ChevronUpIcon =
        VectorPath.Parse("M7 14l5-5 5 5").WithStroke(2, LineCap.Round, LineJoin.Round);

    /// <summary>
    /// A tree over the app's visible rows: <paramref name="rows"/>[0..<paramref name="count"/>) in order, each with its
    /// depth and whether it has children and is open (the app keeps the array; it is not copied). Only the rows near
    /// the viewport are described. One Tab stop: Up and Down move, Home, End, Page Up and Page Down jump, Right opens a
    /// row or steps into it, Left closes it or steps to its parent, Enter activates, typing finds a row by its label.
    /// A click selects; the chevron opens and closes. Every change sets <see cref="TreeState.Action"/> and
    /// <see cref="TreeState.Target"/> and delivers <paramref name="changed"/>: the app opens or closes the row in its
    /// data and flattens it again. Fills its parent. When the rows carry <see cref="TreeRow.Id"/>s, opening a row
    /// slides its children out from under it and the rows below make room; closing tucks them back.
    /// </summary>
    private Element<TMsg> TreeViewCore(
        TreeState state, TreeRow[] rows, int count, TMsg changed, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(rows);
        count = Math.Clamp(count, 0, rows.Length);
        state.Rows = rows;
        state.Count = count;
        if (state.Selected >= count)
        {
            state.Selected = count - 1;
        }

        Element<TMsg> list = ColumnCore().FillWidth().Grow().Padding(4).Virtualize(count, MathF.Max(1, state.RowHeight))
            .Scrollbars();
        // Rows matched by position would slide another row's label into each place, so only rows with ids move.
        if (count > 0 && rows[0].Id >= 0)
        {
            list.Animate(Theme.Spring);
        }
        else
        {
            list.Snap();
        }

        ref ElementDesc<TMsg> desc = ref Items[list.Index];
        desc.Part = ControlPart.Tree;
        desc.Control = state;
        desc.Click = changed;
        desc.Roving = Roving.List;
        desc.Role = Role.Tree;
        using (ChildScope<TMsg> window = list.Begin())
        {
            for (int i = window.First; i < window.End; i++)
            {
                TreeItem(state, in rows[i], i, changed);
            }
        }

        return list;
    }

    private void TreeItem(TreeState state, in TreeRow row, int index, TMsg changed)
    {
        bool selected = index == state.Selected;
        Element<TMsg> item = RowCore().Id(row.Id >= 0 ? row.Id : index).Padding(new Edges(0, 0, 8, 0)).Gap(4)
            .AlignItems(Align.Center).Radius(MathF.Max(0, Theme.Radius - 2))
            .Fill(selected ? Theme.Selection : ColorF.Transparent).HoverFill(selected ? Theme.Selection : Theme.Hover)
            .OnClick(changed).Role(Role.TreeItem, selected);
        ref ElementDesc<TMsg> desc = ref Items[item.Index];
        desc.Part = ControlPart.TreeRow;
        desc.Control = state;
        desc.OptionIndex = index;
        desc.Expanded = row.HasChildren && row.Expanded;
        using (item.Begin())
        {
            // The chevron's target is everything before it, the row's full height: the arrow alone is small.
            Element<TMsg> chevron = RowCore().Id(1).Width(4 + (row.Depth * TreeIndent) + 16).FillHeight()
                .AlignItems(Align.Center).Justify(Justify.End).Role(Role.Decoration);
            ref ElementDesc<TMsg> chevronDesc = ref Items[chevron.Index];
            chevronDesc.Part = ControlPart.TreeChevron;
            chevronDesc.Control = state;
            chevronDesc.OptionIndex = index;
            if (row.HasChildren)
            {
                using (chevron.Begin())
                {
                    if (row.Id >= 0)
                    {
                        Icon(ChevronRightIcon).Id(1).Size(16, 16).TextColor(Theme.MutedText)
                            .Rotate(row.Expanded ? 90 : 0); // it turns
                    }
                    else
                    {
                        Icon(row.Expanded ? ChevronDownIcon : ChevronRightIcon).Id(1).Size(16, 16)
                            .TextColor(Theme.MutedText);
                    }
                }
            }

            if (row.Icon is { } icon)
            {
                Icon(icon).Id(2).Size(16, 16).TextColor(row.IconColor ?? Theme.MutedText).Role(Role.Decoration);
            }

            if (row.Detail is null)
            {
                Text(row.Label).Id(3).Grow().Ellipsis();
            }
            else
            {
                Text(row.Label).Id(3).Ellipsis();
                Text(row.Detail).Id(4).Grow().Ellipsis().TextColor(Theme.MutedText);
            }
        }
    }

    /// <summary>
    /// A table: a header with each of <paramref name="state"/>'s columns, and below it <paramref name="count"/> rows of
    /// which only those near the viewport are described. Open it with <c>Begin()</c> (always) and describe rows
    /// <c>First</c> to <c>End</c> with <see cref="TableRow"/>, one element per column in each. Clicking a sortable
    /// title sorts by it (again: the other way); dragging a title's right edge resizes its column. A click selects a
    /// row, Ctrl+click adds or removes one, Shift+click selects a range, a double click activates; from the keyboard,
    /// Up, Down, Home, End, Page Up and Page Down move (Shift extends, Ctrl moves without selecting, Ctrl+Space
    /// toggles), Ctrl+A selects all and Enter activates. Every change sets <see cref="TableState.Action"/> and
    /// <see cref="TableState.Target"/> and delivers <paramref name="changed"/>. Fills its parent.
    /// </summary>
    /// <example><code>
    /// using (var rows = ui.Table(table, files.Length, Msg.Table).Begin())
    ///     for (int r = rows.First; r &lt; rows.End; r++)
    ///         using (ui.TableRow(table, r).Begin())
    ///         {
    ///             ui.Text(files[r].Name);
    ///             ui.Text($"{files[r].Size} KB");
    ///         }
    /// </code></example>
    private Element<TMsg> TableCore(
        TableState state, int count, TMsg changed, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(state);
        state.SetCount(count);
        Element<TMsg> table = ColumnCore().FillWidth().Clip().Role(Role.Table);
        if (!state.FitRows)
        {
            table.Grow();
        }

        ref ElementDesc<TMsg> tableDesc = ref Items[table.Index];
        tableDesc.Part = ControlPart.Table;
        tableDesc.Control = state;
        Push(table.Index); // closed with the body, when the app's Begin() on it is disposed

        bool sideways = state.ScrollSideways;
        // The header clips; its titles sit in a row as wide as the columns, which moves sideways with the body.
        Element<TMsg> header = RowCore().Id("gpu-cs.table.header").FillWidth().Height(state.HeaderHeight)
            .Fill(Theme.Surface).Clip();
        Items[header.Index].Part = ControlPart.TableHeader;
        using (header.Begin())
        {
            Element<TMsg> titles = RowCore().Id(1).FillWidth().FillHeight().Padding(4, 0).Role(Role.TableRow);
            if (sideways)
            {
                titles.MinWidth(state.TotalWidth + 8);
            }

            ref ElementDesc<TMsg> titlesDesc = ref Items[titles.Index];
            titlesDesc.Part = ControlPart.ColumnTitles;
            titlesDesc.Control = state;
            if (state.MovableColumns)
            {
                titles.OnDrop(changed);
            }

            // A title being dragged leaves a gap where it would land, and its column's cells are shown there.
            int moving = Drag.Active && state.MovableColumns ? state.MovingColumn : -1;
            state.OrderFor(moving, moving >= 0 ? Drag.Slot : -1);
            using (titles.Begin())
            {
                ReadOnlySpan<int> order = state.ShownOrder;
                for (int place = 0; place < order.Length; place++)
                {
                    int column = order[place];
                    if (column == moving)
                    {
                        Element<TMsg> gap = DropGapCore().Id("gpu-cs.table.gap").Width(state.Widths[column])
                            .FillHeight();
                        ShrinkToFit(state, column, ref Items[gap.Index].Layout);
                        continue;
                    }

                    HeaderCell(state, column, changed);
                }
            }

            if (moving >= 0)
            {
                MovingTitle(state, moving);
            }
        }

        BoxCore().Id("gpu-cs.table.rule").Height(1).FillWidth().Fill(Theme.Border).Role(Role.Decoration);

        float rowHeight = MathF.Max(1, state.RowHeight);
        // While more rows are fetched, one more after the last says so (LoadingRow); the app's rows stop before it.
        int rows = state.Loading ? state.Count + 1 : state.Count;
        Element<TMsg> body = ColumnCore().Id("gpu-cs.table.body").FillWidth().Padding(4)
            .Virtualize(rows, rowHeight).Scrollbars();
        if (state.FitRows)
        {
            body.Height((rows * rowHeight) + 8);
        }
        else
        {
            body.Grow();
        }

        if (sideways)
        {
            body.Scroll(ScrollMode.Both);
        }

        ref ElementDesc<TMsg> bodyDesc = ref Items[body.Index];
        bodyDesc.Part = ControlPart.TableBody;
        bodyDesc.Control = state;
        bodyDesc.Click = changed;
        if (state.Selectable)
        {
            bodyDesc.Roving = Roving.List;
        }

        bodyDesc.Role = Role.Group;
        bodyDesc.KeyTo = table.Index + 1;
        return body;
    }

    // The row after the last while more are fetched: a spinner and what it's waiting for, heard as a status.
    private static readonly VectorPath LoadingSpinnerArc =
        VectorPath.Parse("M12 3a9 9 0 1 1-9 9").WithStroke(2.5f, LineCap.Round, LineJoin.Round);

    private void LoadingRow(TableState state)
    {
        Element<TMsg> row = RowCore().Id("gpu-cs.table.loading").FillWidth().Height(MathF.Max(1, state.RowHeight))
            .Padding(state.CellPadding, 0).Gap(8).AlignItems(Align.Center).Role(Role.Status).HitTest(false);
        using (row.Begin())
        {
            Icon(LoadingSpinnerArc, id: 1, label: "Loading more rows").Size(16, 16).TextColor(Theme.Accent)
                .Loop(Compositing.LoopKind.Spin, 0.9f).ProgressValue(-1);
            TextCore("Loading more rows").Id(2).TextColor(Theme.MutedText).Role(Role.Decoration);
        }
    }

    private void HeaderCell(TableState state, int column, TMsg changed)
    {
        TableColumn definition = state.Columns[column];
        float width = state.Widths[column];
        bool sorted = state.SortColumn == column;
        // Pinned or scrolling under what is, a title's text goes with it only if it clips, as a row's cells do.
        bool pinned = state.PinsAtStart + state.PinsAtEnd > 0;
        Element<TMsg> cell = RowCore().Id(column).Width(width).Padding(state.CellPadding, 0).Gap(4)
            .AlignItems(Align.Center)
            .Clip(pinned)
            .Role(Role.ColumnHeader);
        ShrinkToFit(state, column, ref Items[cell.Index].Layout);
        if (definition.Share > 0)
        {
            cell.Grow(definition.Share);
        }

        if (definition.Sortable)
        {
            cell.HoverFill(Theme.Hover).PressedFill(Theme.Pressed).OnClick(changed);
        }

        if (state.MovableColumns)
        {
            cell.Draggable(column, DragAxis.Horizontal);
        }

        cell.Tooltip(state.HeaderTooltip(column));

        ref ElementDesc<TMsg> desc = ref Items[cell.Index];
        desc.Part = ControlPart.Header;
        desc.Control = state;
        desc.OptionIndex = column;
        desc.Label = definition.Header;
        if (sorted)
        {
            desc.Description = state.SortDescending ? "sorted descending" : "sorted ascending";
        }

        using (cell.Begin())
        {
            if (definition.Align == TextAlign.End)
            {
                Spacer().Id(4);
            }

            Text(definition.Header).Id(1).Bold().FontSize(Theme.FontSize - 1).TextColor(Theme.MutedText).Ellipsis()
                .TextAlign(definition.Align).Grow(definition.Align == TextAlign.End ? 0 : 1);
            if (sorted)
            {
                Icon(state.SortDescending ? ChevronDownIcon : ChevronUpIcon).Id(2).Size(14, 14)
                    .TextColor(Theme.MutedText);
            }

            // Past the title's padding to the column's end: 6 px wide, its line 1 px in from the column's edge.
            string edgeTip = state.EdgeDoubleClick == EdgeDoubleClick.Reset ? ColumnEdgeResetTip : ColumnEdgeTip;
            Element<TMsg> edge = BoxCore().Id(3).Pin(Align.End, Align.Start, state.CellPadding, 0)
                .Size(6, state.HeaderHeight)
                .Role(Role.Decoration).Tooltip(edgeTip);
            ref ElementDesc<TMsg> edgeDesc = ref Items[edge.Index];
            edgeDesc.Part = ControlPart.ColumnEdge;
            edgeDesc.Control = state;
            edgeDesc.OptionIndex = column;
            edgeDesc.Click = changed;
            using (edge.Begin())
            {
                BoxCore().Id(1).Absolute(5, 6).Size(1, state.HeaderHeight - 12).Fill(Theme.Border);
            }
        }
    }

    // The title being dragged, lifted off the header under the pointer.
    private void MovingTitle(TableState state, int column)
    {
        using (DragPreviewCore().Id("gpu-cs.table.moving").Begin())
        {
            Element<TMsg> title = RowCore().Id(1).Width(Drag.SourceSize.X).Height(Drag.SourceSize.Y).Padding(8, 0)
                .AlignItems(Align.Center).Fill(Theme.RaisedSurface).Radius(MathF.Max(0, Theme.Radius - 2)).Lifted();
            using (title.Begin())
            {
                Text(state.Columns[column].Header).Id(1).Grow().Bold().FontSize(Theme.FontSize - 1).Ellipsis()
                    .TextAlign(state.Columns[column].Align);
            }
        }
    }

    /// <summary>
    /// One row of a <see cref="Table"/>, inside its <c>Begin()</c>: describe one element per column in it (text, or a
    /// row of an icon and text); each is given its column's width, padding and alignment, and read as a cell. A
    /// <c>fill:</c> or <c>hoverFill:</c> given it is for when it isn't selected: a selected row keeps
    /// <see cref="Theme.Selection"/>. <see cref="TableState.Striped"/> stripes the rows.
    /// </summary>
    [SetsId]
    private Element<TMsg> TableRowCore(
        TableState state, int row, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(state);
        ref ElementDesc<TMsg> body = ref Items[_stack[_depth - 1]];
        if (body.Part != ControlPart.TableBody)
        {
            throw new InvalidOperationException("TableRow() goes inside a Table()'s Begin().");
        }

        bool selected = state.Selectable && state.IsSelected(row);

        // A table that selects cells fills the chosen cell, not its row.
        bool filled = selected && !state.CellSelection;
        bool stripe = state.Striped && row % 2 == 1;
        ColorF fill = (filled, stripe) switch
        {
            (true, _) => Theme.Selection,
            (_, true) => Theme.Stripe,
            _ => ColorF.Transparent,
        };
        Element<TMsg> item = RowCore().Id(row).Height(MathF.Max(1, state.RowHeight)).AlignItems(Align.Center)
            .Radius(MathF.Max(0, Theme.Radius - 2)).Fill(fill)
            .Role(Role.TableRow, selected);
        if (state.Selectable)
        {
            item.HoverFill(filled ? Theme.Selection : Theme.Hover).OnClick(body.Click);
        }

        if (state.ScrollSideways)
        {
            item.MinWidth(state.TotalWidth);
        }

        ref ElementDesc<TMsg> desc = ref Items[item.Index];
        desc.KeepsSelection = filled;
        desc.Part = ControlPart.TableRow;
        desc.Control = state;
        desc.OptionIndex = row;
        return item;
    }

    // A table that doesn't scroll sideways fits its columns: where they add up to more than it has, each gives way in
    // proportion to its width, down to its MinWidth, the titles and the cells alike so they stay over each other.
    private static void ShrinkToFit(TableState state, int column, ref LayoutStyle layout)
    {
        if (state.ScrollSideways)
        {
            return;
        }

        layout.Shrink = true;
        layout.MinWidth = MathF.Min(state.Columns[column].MinWidth, state.Widths[column]);
    }

    // Closing a table row: its cells take their columns' widths, and are put in the order the columns are shown.
    private void SizeCells(int row)
    {
        var state = (TableState)Items[row].Control!;
        bool focusRow = state.CellSelection && state.Selectable && Items[row].OptionIndex == state.FocusRow;
        int column = 0;
        for (int child = Items[row].FirstChild;
             child >= 0 && column < state.Widths.Length;
             child = Items[child].NextSibling, column++)
        {
            ref ElementDesc<TMsg> cell = ref Items[child];
            if (!cell.HasKey)
            {
                // Known by its column, not its place, so moving the column (by a drag or by the app) doesn't swap
                // what the cells keep: a focused field's text, a toggle's state.
                cell.Key = ElementIds.Of(CellKeyBase + column);
                cell.HasKey = true;
            }

            cell.Layout.Width = Length.Px(state.Widths[column]);
            cell.Layout.Grow = state.Columns[column].Share;
            cell.Layout.GrowFromZero = false;
            ShrinkToFit(state, column, ref cell.Layout);
            if (cell.Layout.Padding == default)
            {
                cell.Layout.Padding = Edges.Symmetric(state.CellPadding, 0);
            }

            cell.Layout.Clip = true;
            if (cell.HasText)
            {
                cell.Text.Ellipsis = true;
                cell.Text.Align = state.Columns[column].Align;
            }

            if (cell.Role == Role.None)
            {
                cell.Role = Role.TableCell;
            }

            if (focusRow && column == state.FocusColumn)
            {
                ActiveCell(ref cell);
            }
        }

        if (column == state.Widths.Length && !IsInOrder(state.ShownOrder))
        {
            ShowCellsInOrder(row, state.ShownOrder);
        }
    }

    // The cell chosen in a table that selects cells: filled as a selected row is, heard as selected, and the one the
    // focus ring goes round.
    private void ActiveCell(ref ElementDesc<TMsg> cell)
    {
        cell.Paint.Fill = Theme.Selection;
        cell.Paint.Radius = MathF.Max(0, Theme.Radius - 2);
        cell.Checked = true;
        if (cell.Part == ControlPart.None)
        {
            cell.Part = ControlPart.ActiveCell;
        }
    }

    // A key no app's long key is likely to be: the cells of a table whose columns move are known by their column.
    private const long CellKeyBase = 0x3A_7AB1_E000_0000;

    private static bool IsInOrder(ReadOnlySpan<int> order)
    {
        for (int place = 0; place < order.Length; place++)
        {
            if (order[place] != place)
            {
                return false;
            }
        }

        return true;
    }

    // Relinks a row's cells, made in the columns' order, in the order they're shown; anything after them stays last.
    private void ShowCellsInOrder(int row, ReadOnlySpan<int> order)
    {
        Span<int> cells = order.Length <= 64 ? stackalloc int[order.Length] : new int[order.Length];
        int child = Items[row].FirstChild;
        for (int column = 0; column < cells.Length; column++)
        {
            cells[column] = child;
            child = Items[child].NextSibling;
        }

        int rest = child;
        Items[row].FirstChild = cells[order[0]];
        for (int place = 0; place < order.Length - 1; place++)
        {
            Items[cells[order[place]]].NextSibling = cells[order[place + 1]];
        }

        int last = cells[order[^1]];
        Items[last].NextSibling = rest;
        if (rest < 0)
        {
            Items[row].LastChild = last;
        }
    }
}
