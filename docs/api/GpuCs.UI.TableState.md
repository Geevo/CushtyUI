# TableState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: App-owned state of a `Table`: keep one instance per table and pass it on every render. It holds the columns and their widths, the sort the header shows, and which rows are selected (by index: when the app sorts or filters, it decides what stays selected).

- `TableState(params TableColumn[] columns)`
- `TableAction Action { get; internal set; }`: What the last message asks for.
- `int Anchor { get; set; }`: Where a Shift range starts.
- `bool Boxing { get; }`: A selection box is held: each row it spans sends `TableAction.Select`, and letting it go sends one more with this false, so an app can wait for that to do what a row's focus starts (a preview).
- `float CellPadding { get; }`: Horizontal cell padding in logical px for the current density.
- `bool CellSelection { get; set; }`: Cells are chosen rather than rows, as in a spreadsheet: a click picks the cell under it, Left and Right move across the columns in the order they're shown and Up and Down along the rows, and the chosen cell, at `TableState.FocusRow` and `TableState.FocusColumn`, is filled with `Theme.Selection` and has the focus ring round it. One row is selected, the cell's: Ctrl and Shift don't add rows, and there's no selection box. Each move sends `TableAction.Select`, and Enter or a double click `TableAction.Activate`, the app reading the column from `TableState.FocusColumn`. Off by default.
- `ReadOnlySpan<int> ColumnOrder { get; }`: Which column is shown at each place, left to right: indexes into `TableState.Columns`. Moving a column changes it; an app that keeps the user's order sets it back with `MoveColumn`.
- `TableColumn[] Columns { get; }`
- `int Count { get; private set; }`: Rows in the table as last described.
- `TableDensity Density { get; set; }`: How close the rows sit: setting it sets `TableState.RowHeight` (24, 28 or 40 px), and the header's height and the cells' side padding follow it. Set `TableState.RowHeight` after it for rows of another height.
- `EdgeDoubleClick EdgeDoubleClick { get; set; }`: What a double click on a column's edge does: fits the column to what it shows (the default), or puts back the width it was made with. Either sends `TableAction.Resize` if the width changes.
- `bool FitRows { get; set; }`: The table is as tall as its header and rows, for a table on a page that scrolls (in a card, a settings page). Off by default: the table fills its parent and its rows scroll in it, for a long list in a pane.
- `int FocusColumn { get; set; }`: The column of the cell chosen with `TableState.CellSelection`, an index into `TableState.Columns`, or -1 before one is.
- `int FocusRow { get; set; }`: The row the keyboard is on: Up and Down move from it, Enter activates it. -1 for none.
- `float HeaderHeight { get; }`: Header row height in logical px for the current density.
- `bool IsTypeAheadShown { get; }`: Whether the type-ahead overlay bubble is currently visible.
- `int LoadAhead { get; set; }`: How many rows before the last the rows on screen reach for more to be asked for. 20 by default.
- `bool Loading { get; set; }`: Whether rows are being fetched: a row with a spinner shows after the last, and no more are asked for. The table sets it as it sends `TableAction.LoadMore`; set it false when the rows have come (or the fetch failed).
- `bool MoreToLoad { get; set; }`: Whether there are rows past `TableState.Count` still to fetch, as for a list read a page at a time: the table then sends `TableAction.LoadMore` when the rows on screen come within `TableState.LoadAhead` of the last, once for each count. Set it false when a fetch brings nothing more.
- `bool MovableColumns { get; set; }`: A title dragged sideways moves its column, the rows' cells with it, and the table's message says so (`TableAction.MoveColumn`). The app still describes each row's cells in the order of `TableState.Columns`; the table shows them in `TableState.ColumnOrder`. Off by default.
- `int MovingColumnIndex { get; }`: Index of the column currently being dragged, or -1.
- `int PinnedAtEnd { get; set; }`: How many columns, the last in `TableState.ColumnOrder`, stay at the table's end as its rows scroll sideways.
- `int PinnedAtStart { get; set; }`: How many columns, the first in `TableState.ColumnOrder`, stay at the table's start while its rows scroll sideways (`TableState.ScrollSideways`), as a spreadsheet's frozen columns: the others scroll under them.
- `int PinsAtEnd { get; }`: Number of columns currently pinned at the end edge.
- `int PinsAtStart { get; }`: Number of columns currently pinned at the start edge.
- `float RowHeight { get; set; }`: Each row's height in logical px, `Ui.ListRowHeight` by default: 48 or so for a cell of two lines, a name over an email.
- `bool ScrollSideways { get; set; }`: When the columns are wider than the table, its rows scroll sideways (Shift+wheel, a touchpad, the bar) and the header moves with them. Off by default: the columns then give way where the table is narrower than they add up to, each in proportion to its width and down to its `TableColumn.MinWidth`.
- `bool Selectable { get; set; }`: Rows select from a click and the arrow keys (on by default). Off for a table that only shows things, whose rows hold their own buttons: no highlight follows the pointer and a click on a row does nothing.
- `int SelectedCount { get; private set; }`: How many rows are selected.
- `bool SelectionBox { get; set; }`: A press on a row anywhere but a control in it, or under the rows, that moves on draws a box and selects the rows it spans, scrolling them at their top or bottom edge; with Ctrl it adds them to what was selected (on by default, for a selectable table). A row the app drags itself (`onDrag:`, `draggable:`) keeps its drag: drag out from its name cell to have both. Off: a press and move does nothing more than the press.
- `RectF SelectionBoxBounds { get; }`: Bounds of the active drag-selection box in the table's local coordinates.
- `ReadOnlySpan<int> ShownOrder { get; }`: Display order of columns for the current render (accounting for a column drag).
- `int SortColumn { get; set; }`: The column the header shows as sorted, or -1.
- `bool SortDescending { get; set; }`: The sort runs from the largest down.
- `bool SpaceToggles { get; set; }`: Space toggles the focused row's selection, as in a list of files to tick, rather than selecting it alone; Ctrl+Space toggles either way. Not with `TableState.CellSelection`, where Space keeps the chosen cell's row.
- `bool Striped { get; set; }`: Every other row has `Theme.Stripe` laid over it, the second, fourth and on, so a wide row is easy to follow across. A selected row keeps `Theme.Selection`. Off by default.
- `int Target { get; internal set; }`: The row (or, for a sort or resize, the column) the last message is about.
- `float TotalWidth { get; }`: The columns' widths added up, in logical px.
- `Func<int, string>? TypeAhead { get; set; }`: A row's name, for type-ahead: with it set, letters typed on the table select the first row from the current one whose name starts with them (typed within a second of each other, ignoring case), scroll it into view and show what was typed in a bubble at the table's corner; the same letter again steps to the next name it starts, as in a file manager. The row is in the table's order, as `TableRow` gets it. Null (the default): no type-ahead.
- `static double TypeAheadSeconds = 1`: How long after the last letter typed the next one starts a new name, and the bubble goes.
- `ReadOnlySpan<char> Typed { get; }`: What has been typed on the table for type-ahead, while its bubble shows; empty otherwise.
- `float[] Widths { get; }`: Each column's width in logical px, as the user left it.
- `void ClearSelection()`: Deselects every row.
- `string? HeaderTooltip(int column)`: Tooltip shown on the header cell for `column`, if any.
- `bool IsSelected(int row)`
- `void MoveColumn(int column, int place)`: Shows `column` at `place` (0 the leftmost), the others in order.
- `void OrderFor(int moving, int slot)`: Computes `TableState.ShownOrder` for a drag of `moving` to `slot`.
- `void Reset(int count)`: The rows were replaced (another folder, a filter): forgets the selection, the focus and the anchor, and takes the new row count now rather than at the next render, so `Select` reaches every row straight away. Use it to select again the rows that were selected before.
- `void Select(int row, bool selected = true)`: Selects or deselects one row.
- `void SelectAll()`: Selects every row.
- `void SelectRange(int from, int to, bool add = false)`: Selects the rows from `from` to `to` (either order): only those, or with `add` those as well as what is selected already (Ctrl+Shift+click).
- `void SetCount(int count)`: Binds the current render's row count and clamps focus/selection state.
