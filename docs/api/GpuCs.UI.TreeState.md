# TreeState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: App-owned state of a `TreeView`: keep one instance per tree and pass it on every render. The tree writes `TreeState.Selected` and, with each message, `TreeState.Action` and `TreeState.Target`; the app opens and closes rows in its own data and flattens it again.

- `TreeState(int selected = -1)`: App-owned state of a `TreeView`: keep one instance per tree and pass it on every render. The tree writes `TreeState.Selected` and, with each message, `TreeState.Action` and `TreeState.Target`; the app opens and closes rows in its own data and flattens it again.
- `TreeAction Action { get; internal set; }`: What the last message asks for.
- `float Indent { get; set; }`: How far each level is set in from the one above, in logical px: 16 by default; a deep tree (an element inspector's) keeps its names in view with less.
- `bool OpenOnClick { get; set; }`: A click anywhere on a row with children selects it and opens or closes it, as in an editor's file tree. Off (the default), a click selects and only the chevron, or a double click, opens one.
- `float RowHeight { get; set; }`: Each row's height in logical px, `Ui.ListRowHeight` by default; an editor's file tree, dense, has 22 or 24.
- `int Selected { get; set; }`: The selected row (an index into the rows), or -1.
- `int Target { get; internal set; }`: The row the last message is about.
- `int BindRows(TreeRow[] rows, int count)`: Binds the current render's visible rows and clamps `TreeState.Selected`.
