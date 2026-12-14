# TableAction

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Enum: What the user asked a `Table` for: read it in the table's message.

- `Activate`: Enter, or a double click, on `TableState.FocusRow`.
- `LoadMore`: The rows on screen came near the last of `TableState.Count` while `TableState.MoreToLoad`: `TableState.Target` is the count, and `TableState.Loading` is already true. Fetch the next rows, then add them and set Loading false.
- `MoveColumn`: A column was dragged to another place (`TableState.MovableColumns`): `TableState.Target` is the column, and `TableState.ColumnOrder` already says where each now is.
- `None`
- `Resize`: A column's width changed (`TableState.Widths`): its edge dragged, or double-clicked to fit what it shows.
- `Select`: The selection changed (or the focus moved across rows, or across cells with `TableState.CellSelection`), or a selection box was let go (`TableState.Boxing` is false again).
- `Sort`: Sort by `TableState.SortColumn`, `TableState.SortDescending` (already set).
