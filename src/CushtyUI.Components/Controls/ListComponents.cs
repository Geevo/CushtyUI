using System.Buffers;
using System.Runtime.CompilerServices;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

public static partial class UiComponents
{
    private const string ColumnEdgeTip = "Drag to resize; double-click to fit";
    private const string ColumnEdgeResetTip = "Drag to resize; double-click to reset";

    private static readonly VectorPath ChevronUpIcon =
        VectorPath.Parse("M7 14l5-5 5 5").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath LoadingSpinnerArc =
        VectorPath.Parse("M12 3a9 9 0 1 1-9 9").WithStroke(2.5f, LineCap.Round, LineJoin.Round);

    /// <summary>
    /// Opens a split container (<c>using (Split(state, changed)) { ... }</c>) with a draggable divider inserted between
    /// its two child panes. Describe exactly two pane containers inside its <c>using</c> block.
    /// </summary>
    private static Element<TMsg> SplitCore<TMsg>(
        Ui<TMsg> ui,
        SplitState state,
        TMsg changed,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        return ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .FillWidth()
            .FillHeight()
            .AlignItems(Align.Stretch)
            .Tag(state)
            .ClickMessage(changed)
            .Layout(state.Layout)
            .OnClose(AddDivider);
    }

    // Closing a split: its divider goes in after the first pane.
    private static void AddDivider<TMsg>(Ui<TMsg> ui, Element<TMsg> split) where TMsg : struct
    {
        if (split.FirstChild is not { } first)
        {
            return;
        }

        Theme theme = ui.Theme;
        var state = (SplitState)split.TagObject!;
        bool row = ui.Parent.Direction == Axis.Row;
        state.Row = row;
        if (state.DividerDrag.Held)
        {
            ui.PlaceAtOnce();
        }

        TMsg changed = ui.ParentClick;
        Element<TMsg> divider = ui.Box(id: "cushtyui.split.divider", role: Role.Separator)
            .Direction(row ? Axis.Row : Axis.Column)
            .Justify(Justify.Center)
            .AlignItems(Align.Stretch)
            .HoverFill(theme.Hover)
            .PressedFill(theme.Pressed)
            .OnDrag(state.DividerDrag, changed)
            .OnStep(state.DividerSteps, changed, row ? Axis.Row : Axis.Column)
            .Cursor(row ? PointerCursor.ResizeHorizontal : PointerCursor.ResizeVertical)
            .Value(state)
            .NamedByParent();
        Length thickness = SplitState.DividerThickness;
        using (ui.Open(row ? divider.Width(thickness) : divider.Height(thickness)))
        {
            Element<TMsg> line = ui.Box(role: Role.Decoration).Fill(theme.Border);
            if (row)
            {
                line.Width(1);
            }
            else
            {
                line.Height(1);
            }
        }

        divider.MoveAfter(first);
    }

    extension<TMsg>(Ui<TMsg>) where TMsg : struct
    {
        /// <summary>
        /// Thickness of a split's divider along the split, in logical px (a 1 px line in the middle).
        /// </summary>
        public static float DividerSize => SplitState.DividerThickness;
    }

    /// <summary>
    /// A virtualised tree over the app's visible rows, each its icon, label and detail. For rows of the app's own
    /// content (a coloured name, a field to rename one), open a <c>TreeItems</c> instead.
    /// </summary>
    private static Element<TMsg> TreeViewCore<TMsg>(
        Ui<TMsg> ui,
        TreeState state,
        TreeRow[] rows,
        int count,
        TMsg changed,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Element<TMsg> list = TreeItemsCore(ui, state, rows, count, changed, callerFile, callerLine, callerMember);
        using (Container<TMsg> open = ui.Open(list))
        {
            foreach (int row in open.RowsOnScreen)
            {
                TreeLabel(ui, in rows[row], TreeItemCore(ui, state, row));
            }
        }

        return list;
    }

    /// <summary>
    /// A <c>TreeView</c> whose rows the app describes:
    /// <c>using (Container tree = TreeItems(state, rows, count, changed)) { ... }</c>, and inside it, for each
    /// <c>int row in tree.RowsOnScreen</c>, a <c>TreeItem(state, row)</c> with the row's content in its <c>using</c>.
    /// </summary>
    private static Element<TMsg> TreeItemsCore<TMsg>(
        Ui<TMsg> ui,
        TreeState state,
        TreeRow[] rows,
        int count,
        TMsg changed,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(rows);
        count = state.BindRows(rows, count);
        Element<TMsg> list = ui.Box(
                role: Role.Tree,
                callerFile: callerFile,
                callerLine: callerLine,
                callerMember: callerMember)
            .Direction(Axis.Column)
            .FillWidth()
            .Grow()
            .Pad(4)
            .Virtualize(count, MathF.Max(1, state.RowHeight))
            .Scrollbars()
            .Tag(state) // its rows are asked for before an id chained on it is known
            .Control(state, changed)
            .ClickMessage(changed) // what its rows send
            .RovingFocus(Roving.List);
        if (count > 0 && rows[0].Id >= 0)
        {
            list.Animate(ui.Theme.Spring); // rows go to their new places as one above opens
        }
        else
        {
            list.Snap();
        }

        return list;
    }

    /// <summary>
    /// One row of a <see cref="TreeItems{TMsg}"/>: its indent and its chevron, and in its <c>using</c> what the app
    /// puts after them. Its <see cref="TreeRow"/> still says how deep it is, whether it opens and what typing finds
    /// it by.
    /// </summary>
    [SetsId]
    private static Element<TMsg> TreeItemCore<TMsg>(
        Ui<TMsg> ui,
        TreeState state,
        int index,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        if (ui.Parent.Tag is not TreeState)
        {
            throw new InvalidOperationException("TreeItem() goes inside a TreeItems()'s using.");
        }

        TreeRow row = state.RowAt(index);
        Theme theme = ui.Theme;
        bool selected = index == state.Selected;
        Element<TMsg> item = ui.Box(
                id: row.Id >= 0 ? row.Id : index,
                callerFile: callerFile,
                callerLine: callerLine,
                callerMember: callerMember)
            .Direction(Axis.Row)
            .PadEnd(8)
            .Gap(4)
            .AlignItems(Align.Center)
            .Radius(MathF.Max(0, theme.Radius - 2))
            .Fill(selected ? theme.Selection : ColorF.Transparent)
            .HoverFill(selected ? theme.Selection : theme.Hover)
            .DragOverFill(theme.Selection)
            .DragOverBorder(1, theme.Accent)
            .OnClick(ui.ParentClick)
            .Role(Role.TreeItem, selected)
            .Level(row.Depth + 1)
            .ClickPart(index);
        if (row.HasChildren)
        {
            item.Expanded(row.Expanded);
        }

        // An open row's chevron points down: clockwise, or the other way right to left.
        float openTurn = AppLanguage.IsRightToLeft ? -90 : 90;

        using (ui.Open(item))
        {
            Element<TMsg> chevron = ui.Box(id: 1, role: Role.Decoration)
                .Direction(Axis.Row)
                .Width(4 + (row.Depth * state.Indent) + 16)
                .FillHeight()
                .AlignItems(Align.Center)
                .Justify(Justify.End);
            if (row.HasChildren)
            {
                using (ui.Open(chevron))
                {
                    if (row.Id >= 0)
                    {
                        ui.Icon(ChevronRightIcon, id: 1)
                            .Size(16, 16)
                            .TextColor(theme.MutedText)
                            .Rotate(row.Expanded ? openTurn : 0);
                    }
                    else
                    {
                        ui.Icon(row.Expanded ? ChevronDownIcon : ChevronRightIcon, id: 1)
                            .Size(16, 16)
                            .TextColor(theme.MutedText);
                    }
                }
            }
        }

        return item;
    }

    // What a TreeView shows in a row after its chevron.
    private static void TreeLabel<TMsg>(Ui<TMsg> ui, in TreeRow row, Element<TMsg> item) where TMsg : struct
    {
        Theme theme = ui.Theme;
        using (ui.Open(item))
        {
            if (row.Icon is { } icon)
            {
                ui.Icon(icon, id: 2)
                    .Size(16, 16)
                    .TextColor(row.IconColor ?? theme.MutedText)
                    .Role(Role.Decoration);
            }

            if (row.Detail is null)
            {
                ui.Text(row.Label, id: 3).Grow().Ellipsis();
            }
            else
            {
                // One line, the label first: a narrow row cuts the detail before the label, not both by half.
                using (ui.Paragraph(id: 3).Grow().Ellipsis())
                {
                    ui.Span(row.Label);
                    ui.Span("  ");
                    ui.Span(row.Detail).TextColor(theme.MutedText);
                }
            }
        }
    }

    /// <summary>
    /// Opens a virtualised table (<c>using (Container table = Table(state, count, changed)) { ... }</c>) with sortable,
    /// resizable, and movable columns. Read <c>VirtualWindow rows = table.RowsOnScreen;</c> first inside the
    /// <c>using</c> block, then describe each visible row with <see cref="TableRow{TMsg}"/>.
    /// </summary>
    private static Element<TMsg> TableCore<TMsg>(
        Ui<TMsg> ui,
        TableState state,
        int count,
        TMsg changed,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        state.SetCount(count);
        Theme theme = ui.Theme;
        Element<TMsg> table = ui.Box(
                role: Role.Table,
                callerFile: callerFile,
                callerLine: callerLine,
                callerMember: callerMember)
            .Direction(Axis.Column)
            .FillWidth()
            .Clip()
            .Tag(state)
            .Control(state, changed)
            .OnClose(FinalizeTable);
        if (!state.FitRows)
        {
            table.Grow();
        }

        ui.Open(table);

        bool sideways = state.ScrollSideways;
        using (ui.Row(id: "cushtyui.table.header")
            .FillWidth()
            .Height(state.HeaderHeight)
            .Clip()
            .FollowSideways())
        {
            Container<TMsg> titles = ui.Row(id: 1, role: Role.TableRow)
                .FillWidth()
                .FillHeight()
                .PadX(4)
                .ClickPart(state.TitlesPart)
                .PinCells(state.PinsAtStart, state.PinsAtEnd);
            if (sideways)
            {
                titles.MinWidth(state.TotalWidth + 8);
            }

            if (state.MovableColumns)
            {
                titles.OnDrop(changed);
            }

            int moving = ui.Drag.Active && state.MovableColumns ? state.MovingColumnIndex : -1;
            state.OrderFor(moving, moving >= 0 ? ui.Drag.Slot : -1);
            using (titles)
            {
                ReadOnlySpan<int> order = state.ShownOrder;
                for (int place = 0; place < order.Length; place++)
                {
                    int column = order[place];
                    if (column == moving)
                    {
                        ui.DropGap(id: "cushtyui.table.gap")
                            .SizeForTableColumn(state, column)
                            .FillHeight();
                        continue;
                    }

                    HeaderCell(ui, state, column, changed);
                }
            }

            if (moving >= 0)
            {
                MovingTitle(ui, state, moving);
            }
        }

        ui.Box(id: "cushtyui.table.rule", role: Role.Decoration).Height(1).FillWidth().Fill(theme.Border);

        float rowHeight = MathF.Max(1, state.RowHeight);
        int rows = state.Loading ? state.Count + 1 : state.Count;
        Element<TMsg> body = ui.Box(id: "cushtyui.table.body", role: Role.Group)
            .Direction(Axis.Column)
            .FillWidth()
            .Pad(4)
            .Virtualize(rows, rowHeight, state.Count)
            .Scrollbars()
            .Tag(state) // its rows are asked for before an id chained on it is known
            .MainPart()
            .ClickMessage(changed)
            .ForwardKeyTo(table)
            .ForwardLabelTo(table)
            .ClosesOuter(table)
            .OnClose(FinalizeTableBody);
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

        if (state.Selectable)
        {
            body.RovingFocus(Roving.List);
        }

        return body;
    }

    private static void FinalizeTableBody<TMsg>(Ui<TMsg> ui, Element<TMsg> body) where TMsg : struct
    {
        if (body.TagObject is TableState { Loading: true } state && body.IsVirtualPast(state.Count))
        {
            using (ui.Row(id: "cushtyui.table.loading", role: Role.Status)
                .FillWidth()
                .Height(MathF.Max(1, state.RowHeight))
                .PadX(state.CellPadding)
                .Gap(8)
                .AlignItems(Align.Center)
                .HitTest(false))
            {
                ui.Icon(LoadingSpinnerArc, id: 1, label: CushtyWords.LoadingMoreRows)
                    .Size(16, 16)
                    .TextColor(ui.Theme.Accent)
                    .Loop(Compositing.LoopKind.Spin, 0.9f)
                    .ProgressValue(-1);
                ui.Text(CushtyWords.LoadingMoreRows, id: 2, role: Role.Decoration).TextColor(ui.Theme.MutedText);
            }
        }
    }

    private static void FinalizeTable<TMsg>(Ui<TMsg> ui, Element<TMsg> table) where TMsg : struct
    {
        if (table.TagObject is not TableState state)
        {
            return;
        }

        Theme theme = ui.Theme;
        if (state.Boxing)
        {
            RectF box = state.SelectionBoxBounds;
            ui.Box(id: "cushtyui.table.box", role: Role.Decoration)
                .HitTest(false)
                .Absolute(box.X, box.Y)
                .Size(box.Width, box.Height)
                .Radius(2)
                .Fill(theme.Accent.WithAlpha(0.15f))
                .Border(1, theme.Accent)
                .Snap();
        }

        if (state.IsTypeAheadShown)
        {
            ui.Text(state.Typed, id: "cushtyui.table.typed", role: Role.Status)
                .Pin(Align.End, Align.End, -16, -12)
                .PadX(10).PadY(5)
                .Radius(6)
                .Fill(theme.RaisedSurface)
                .Border(1, theme.Border)
                .Shadow(theme.CardShadow);
        }
    }

    private static void HeaderCell<TMsg>(Ui<TMsg> ui, TableState state, int column, TMsg changed) where TMsg : struct
    {
        Theme theme = ui.Theme;
        TableColumn definition = state.Columns[column];
        bool sorted = state.SortColumn == column;
        bool pinned = state.PinsAtStart + state.PinsAtEnd > 0;
        Element<TMsg> cell = ui.Box(id: column, role: Role.ColumnHeader, label: definition.Header)
            .Direction(Axis.Row)
            .SizeForTableColumn(state, column)
            .PadX(state.CellPadding)
            .Gap(4)
            .AlignItems(Align.Center)
            .Clip(pinned)
            .ClickPart(TableState.TitlePart(column));

        if (definition.Sortable)
        {
            cell.HoverFill(theme.Hover)
                .PressedFill(theme.Pressed)
                .OnClick(changed)
                .TabIndex(-1)
                .FocusOnPress(false);
        }

        if (state.MovableColumns)
        {
            cell.Draggable(column, DragAxis.Horizontal);
        }

        cell.Tooltip(state.HeaderTooltip(column));
        if (sorted)
        {
            cell.Description(state.SortDescending ? "sorted descending" : "sorted ascending");
        }

        using (ui.Open(cell))
        {
            if (definition.Align == TextAlign.End)
            {
                ui.Spacer(id: 4);
            }

            ui.Text(definition.Header, id: 1)
                .Bold()
                .FontSize(theme.FontSize - 1)
                .TextColor(theme.MutedText)
                .Ellipsis()
                .TextAlign(definition.Align)
                .Grow(definition.Align == TextAlign.End ? 0 : 1);
            if (sorted)
            {
                ui.Icon(state.SortDescending ? ChevronDownIcon : ChevronUpIcon, id: 2)
                    .Size(14, 14)
                    .TextColor(theme.MutedText);
            }

            string edgeTip = state.EdgeDoubleClick == EdgeDoubleClick.Reset ? ColumnEdgeResetTip : ColumnEdgeTip;
            using (ui.Column(id: 3, role: Role.Decoration)
                .Pin(Align.End, Align.Start, state.CellPadding, 0)
                .Size(6, state.HeaderHeight)
                .Tooltip(edgeTip)
                .Cursor(PointerCursor.ResizeHorizontal)
                .ClickPart(state.EdgePart(column))
                .OnDrag(state.DragOfEdge(column), changed))
            {
                ui.Box(id: 1).Absolute(5, 6).Size(1, state.HeaderHeight - 12).Fill(theme.Border);
            }
        }
    }

    private static void MovingTitle<TMsg>(Ui<TMsg> ui, TableState state, int column) where TMsg : struct
    {
        Theme theme = ui.Theme;
        using (ui.DragPreview(id: "cushtyui.table.moving"))
        {
            using (ui.Row(id: 1)
                .Width(ui.Drag.SourceSize.X)
                .Height(ui.Drag.SourceSize.Y)
                .PadX(8)
                .AlignItems(Align.Center)
                .Fill(theme.RaisedSurface)
                .Radius(MathF.Max(0, theme.Radius - 2))
                .Lifted())
            {
                ui.Text(state.Columns[column].Header, id: 1)
                    .Grow()
                    .Bold()
                    .FontSize(theme.FontSize - 1)
                    .Ellipsis()
                    .TextAlign(state.Columns[column].Align);
            }
        }
    }

    /// <summary>
    /// Opens one row inside a <see cref="Table{TMsg}"/>'s <c>using</c> block. Describe one child element per column
    /// inside its <c>using</c> block; each receives its column's width, padding, and alignment when the row closes.
    /// </summary>
    [SetsId]
    private static Element<TMsg> TableRowCore<TMsg>(
        Ui<TMsg> ui,
        TableState state,
        int row,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        if (ui.Parent.Tag is not TableState)
        {
            throw new InvalidOperationException("TableRow() goes inside a Table()'s using.");
        }

        Theme theme = ui.Theme;
        bool selected = state.Selectable && state.IsSelected(row);
        bool filled = selected && !state.CellSelection;
        bool stripe = state.Striped && row % 2 == 1;
        ColorF fill = (filled, stripe) switch
        {
            (true, _) => theme.Selection,
            (_, true) => theme.Stripe,
            _ => ColorF.Transparent,
        };
        Element<TMsg> item = ui.Box(
                id: row,
                callerFile: callerFile,
                callerLine: callerLine,
                callerMember: callerMember)
            .Direction(Axis.Row)
            .Height(MathF.Max(1, state.RowHeight))
            .AlignItems(Align.Center)
            .Radius(MathF.Max(0, theme.Radius - 2))
            .Fill(fill)
            .Role(Role.TableRow, selected)
            .PreserveSelectionFill(filled)
            .PinCells(state.PinsAtStart, state.PinsAtEnd)
            .ClickPart(row)
            .Tag(state)
            .OnClose(SizeCells);
        state.RowMade = row;
        if (state.Selectable)
        {
            item.HoverFill(filled ? theme.Selection : theme.Hover).OnClick(ui.ParentClick);
        }

        if (state.ScrollSideways)
        {
            item.MinWidth(state.TotalWidth);
        }

        return item;
    }

    // Closing a table row: its cells take their columns' widths, and are put in the order the columns are shown.
    private static void SizeCells<TMsg>(Ui<TMsg> ui, Element<TMsg> row) where TMsg : struct
    {
        var state = (TableState)row.TagObject!;
        bool focusRow = state.CellSelection && state.Selectable && state.RowMade == state.FocusRow;
        int columns = state.Widths.Length;
        Element<TMsg>[] cells = ArrayPool<Element<TMsg>>.Shared.Rent(columns);
        int column = 0;
        Element<TMsg>? next = row.FirstChild;
        while (next is { } cell && column < columns)
        {
            SizeCell(state, cell, column);
            if (focusRow && column == state.FocusColumn)
            {
                cell.Fill(ui.Theme.Selection)
                    .Radius(MathF.Max(0, ui.Theme.Radius - 2))
                    .Selected(true)
                    .RingsForParent();
            }

            cells[column++] = cell;
            next = cell.NextSibling;
        }

        ReadOnlySpan<int> order = state.ShownOrder;
        if (column == columns && !IsInOrder(order))
        {
            for (int place = 1; place < columns; place++)
            {
                cells[order[place]].MoveAfter(cells[order[place - 1]]);
            }
        }

        ArrayPool<Element<TMsg>>.Shared.Return(cells, clearArray: true);
    }

    private const long CellKeyBase = 0x3A_7AB1_E000_0000;

    private static void SizeCell<TMsg>(TableState state, Element<TMsg> cell, int column) where TMsg : struct
    {
        if (!cell.HasId)
        {
            cell.Id(CellKeyBase + column);
        }

        cell.SizeForTableColumn(state, column).Clip();
        if (!cell.HasPadding)
        {
            cell.PadX(state.CellPadding);
        }

        if (cell.HasText)
        {
            cell.Ellipsis().TextAlign(state.Columns[column].Align);
        }

        if (!cell.HasRole)
        {
            cell.Role(Role.TableCell);
        }
    }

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

    extension<TMsg>(Ui<TMsg>) where TMsg : struct
    {
        /// <summary>
        /// Height of a tree or table row, and of a table's header, in logical px.
        /// </summary>
        public static float ListRowHeight => TableState.StandardRowHeight;
    }

    extension<TMsg>(Element<TMsg> element) where TMsg : struct
    {
        /// <summary>Applies the table column's width, grow weight and shrink-to-fit rule to this element.</summary>
        public Element<TMsg> SizeForTableColumn(TableState state, int column)
        {
            TableColumn definition = state.Columns[column];
            float width = state.Widths[column];
            element.Width(width).Grow(definition.Share);
            if (!state.ScrollSideways)
            {
                element.Shrink().MinWidth(MathF.Min(definition.MinWidth, width));
            }

            return element;
        }
    }
}
