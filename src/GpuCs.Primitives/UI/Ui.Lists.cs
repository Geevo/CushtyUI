using GpuCs.Imaging;

namespace GpuCs.UI;

// Table layout helpers invoked when TableBody and TableRow close.
public sealed partial class Ui<TMsg>
{
    /// <summary>
    /// Height of a tree or table row, and of a table's header, in logical px.
    /// </summary>
    public const float ListRowHeight = 28;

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
