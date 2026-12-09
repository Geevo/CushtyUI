using System.Runtime.CompilerServices;
using GpuCs.Imaging;
using GpuCs.Text;

namespace GpuCs.UI;

public static partial class UiComponents
{
    private const float TreeIndent = 16;
    private const string ColumnEdgeTip = "Drag to resize; double-click to fit";
    private const string ColumnEdgeResetTip = "Drag to resize; double-click to reset";

    private static readonly VectorPath ChevronUpIcon =
        VectorPath.Parse("M7 14l5-5 5 5").WithStroke(2, LineCap.Round, LineJoin.Round);

    /// <summary>Two panes separated by a draggable divider.</summary>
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
            .Part(ControlPart.Split, state)
            .ClickMessage(changed)
            .SplitPosition(state.Position);
    }

    /// <summary>A virtualised tree over the app's visible rows.</summary>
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
            .Padding(4)
            .Virtualize(count, MathF.Max(1, state.RowHeight))
            .Scrollbars()
            .Part(ControlPart.Tree, state)
            .ClickMessage(changed)
            .RovingFocus(Roving.List);
        if (count > 0 && rows[0].Id >= 0)
        {
            list.Animate(ui.Theme.Spring);
        }
        else
        {
            list.Snap();
        }

        using (ChildScope<TMsg> window = list.Begin())
        {
            for (int i = window.First; i < window.End; i++)
            {
                TreeItem(ui, state, in rows[i], i, changed);
            }
        }

        return list;
    }

    private static void TreeItem<TMsg>(Ui<TMsg> ui, TreeState state, in TreeRow row, int index, TMsg changed)
        where TMsg : struct
    {
        Theme theme = ui.Theme;
        bool selected = index == state.Selected;
        Element<TMsg> item = ui.Box(id: row.Id >= 0 ? row.Id : index)
            .Direction(Axis.Row)
            .Padding(new Edges(0, 0, 8, 0))
            .Gap(4)
            .AlignItems(Align.Center)
            .Radius(MathF.Max(0, theme.Radius - 2))
            .Fill(selected ? theme.Selection : ColorF.Transparent)
            .HoverFill(selected ? theme.Selection : theme.Hover)
            .OnClick(changed)
            .Role(Role.TreeItem, selected)
            .Part(ControlPart.TreeRow, state, index);
        if (row.HasChildren)
        {
            item.Expanded(row.Expanded);
        }

        using (item.Begin())
        {
            Element<TMsg> chevron = ui.Box(id: 1, role: Role.Decoration)
                .Direction(Axis.Row)
                .Width(4 + (row.Depth * TreeIndent) + 16)
                .FillHeight()
                .AlignItems(Align.Center)
                .Justify(Justify.End)
                .Part(ControlPart.TreeChevron, state, index);
            if (row.HasChildren)
            {
                using (chevron.Begin())
                {
                    if (row.Id >= 0)
                    {
                        ui.Icon(ChevronRightIcon, id: 1)
                            .Size(16, 16)
                            .TextColor(theme.MutedText)
                            .Rotate(row.Expanded ? 90 : 0);
                    }
                    else
                    {
                        ui.Icon(row.Expanded ? ChevronDownIcon : ChevronRightIcon, id: 1)
                            .Size(16, 16)
                            .TextColor(theme.MutedText);
                    }
                }
            }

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
                ui.Text(row.Label, id: 3).Ellipsis();
                ui.Text(row.Detail, id: 4).Grow().Ellipsis().TextColor(theme.MutedText);
            }
        }
    }

    /// <summary>A virtualised table with sortable, resizable, and movable columns.</summary>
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
            .Part(ControlPart.Table, state);
        if (!state.FitRows)
        {
            table.Grow();
        }

        ui.Open(table);

        bool sideways = state.ScrollSideways;
        using (ui.Row(id: "gpu-cs.table.header")
            .FillWidth()
            .Height(state.HeaderHeight)
            .Fill(theme.Surface)
            .Clip()
            .Part(ControlPart.TableHeader))
        {
            Element<TMsg> titles = ui.Row(id: 1, role: Role.TableRow)
                .FillWidth()
                .FillHeight()
                .Padding(4, 0)
                .Part(ControlPart.ColumnTitles, state);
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
                        Element<TMsg> gap = ui.DropGap(id: "gpu-cs.table.gap")
                            .Width(state.Widths[column])
                            .FillHeight();
                        ApplyShrinkToFit(gap, state, column);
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

        ui.Box(id: "gpu-cs.table.rule", role: Role.Decoration).Height(1).FillWidth().Fill(theme.Border);

        float rowHeight = MathF.Max(1, state.RowHeight);
        int rows = state.Loading ? state.Count + 1 : state.Count;
        Element<TMsg> body = ui.Box(id: "gpu-cs.table.body", role: Role.Group)
            .Direction(Axis.Column)
            .FillWidth()
            .Padding(4)
            .Virtualize(rows, rowHeight)
            .Scrollbars()
            .Part(ControlPart.TableBody, state)
            .ClickMessage(changed)
            .ForwardKeyTo(table);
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

    private static void ApplyShrinkToFit<TMsg>(Element<TMsg> element, TableState state, int column) where TMsg : struct
    {
        if (state.ScrollSideways)
        {
            return;
        }

        element.Shrink().MinWidth(MathF.Min(state.Columns[column].MinWidth, state.Widths[column]));
    }

    private static void HeaderCell<TMsg>(Ui<TMsg> ui, TableState state, int column, TMsg changed) where TMsg : struct
    {
        Theme theme = ui.Theme;
        TableColumn definition = state.Columns[column];
        float width = state.Widths[column];
        bool sorted = state.SortColumn == column;
        bool pinned = state.PinsAtStart + state.PinsAtEnd > 0;
        Element<TMsg> cell = ui.Box(id: column, role: Role.ColumnHeader, label: definition.Header)
            .Direction(Axis.Row)
            .Width(width)
            .Padding(state.CellPadding, 0)
            .Gap(4)
            .AlignItems(Align.Center)
            .Clip(pinned)
            .Part(ControlPart.Header, state, column);
        ApplyShrinkToFit(cell, state, column);
        if (definition.Share > 0)
        {
            cell.Grow(definition.Share);
        }

        if (definition.Sortable)
        {
            cell.HoverFill(theme.Hover).PressedFill(theme.Pressed).OnClick(changed);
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

        using (cell.Begin())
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
            using (ui.Box(id: 3, role: Role.Decoration)
                .Pin(Align.End, Align.Start, state.CellPadding, 0)
                .Size(6, state.HeaderHeight)
                .Tooltip(edgeTip)
                .Part(ControlPart.ColumnEdge, state, column)
                .ClickMessage(changed)
                .Begin())
            {
                ui.Box(id: 1).Absolute(5, 6).Size(1, state.HeaderHeight - 12).Fill(theme.Border);
            }
        }
    }

    private static void MovingTitle<TMsg>(Ui<TMsg> ui, TableState state, int column) where TMsg : struct
    {
        Theme theme = ui.Theme;
        using (ui.DragPreview(id: "gpu-cs.table.moving"))
        {
            using (ui.Row(id: 1)
                .Width(ui.Drag.SourceSize.X)
                .Height(ui.Drag.SourceSize.Y)
                .Padding(8, 0)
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

    /// <summary>One row of a <see cref="Table{TMsg}"/>, inside its <c>using</c>.</summary>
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
        if (ui.Parent.Part != ControlPart.TableBody)
        {
            throw new InvalidOperationException("TableRow() goes inside a Table()'s Begin().");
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
            .Part(ControlPart.TableRow, state, row);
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
}
