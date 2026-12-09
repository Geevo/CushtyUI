namespace GpuCs.UI;

// Table layout helpers invoked when TableRow closes.
public sealed partial class Ui<TMsg>
{
    /// <summary>
    /// Height of a tree or table row, and of a table's header, in logical px.
    /// </summary>
    public const float ListRowHeight = 28;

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

            new Element<TMsg>(this, child).SizeForTableColumn(state, column);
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

public readonly partial struct Element<TMsg>
{
    /// <summary>Applies the table column's width, grow weight and shrink-to-fit rule to this element.</summary>
    public Element<TMsg> SizeForTableColumn(TableState state, int column)
    {
        ref LayoutStyle layout = ref Desc.Layout;
        TableColumn definition = state.Columns[column];
        float width = state.Widths[column];
        layout.Width = Length.Px(width);
        layout.Grow = definition.Share;
        layout.GrowFromZero = false;
        if (!state.ScrollSideways)
        {
            layout.Shrink = true;
            layout.MinWidth = MathF.Min(definition.MinWidth, width);
        }

        return this;
    }
}
