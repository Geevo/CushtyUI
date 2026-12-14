# ListRows

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: The rows of a `Virtualize(rows, edges)` list whose rows are not all one height: chat messages, a feed, a log with wrapped lines. Each row is laid out at its own height, measured when it is first realised and taken as `ListRows.Estimate` until then. The app owns it, like a `TableState`, and says here when rows come and go (`Add`, `Insert`, `Remove`, `Reset`), so the measured heights stay with their rows. The list holds its place: rows inserted or growing above the view (history loaded at the top, a row above measured for the first time) leave what is in view where it is. With `StickToEnd()` the list starts at the bottom and, while it is there, follows rows added at the end.

- `ListRows(float estimate, int capacity = 64)`: The rows of a `Virtualize(rows, edges)` list whose rows are not all one height: chat messages, a feed, a log with wrapped lines. Each row is laid out at its own height, measured when it is first realised and taken as `ListRows.Estimate` until then. The app owns it, like a `TableState`, and says here when rows come and go (`Add`, `Insert`, `Remove`, `Reset`), so the measured heights stay with their rows. The list holds its place: rows inserted or growing above the view (history loaded at the top, a row above measured for the first time) leave what is in view where it is. With `StickToEnd()` the list starts at the bottom and, while it is there, follows rows added at the end.
- `bool AtEnd { get; internal set; }`: The list is scrolled to its end (within a pixel or two) as last presented. A chat shows "jump to latest" while this is false. The list's `edges` message comes when it changes.
- `int Count { get; private set; }`: The number of rows.
- `float Estimate { get; }`: The height a row is taken to be before it is measured.
- `bool NearStart { get; internal set; }`: The list is scrolled to within a screen of its first row: time to load older rows, if there are any. The list's `edges` message comes when it changes.
- `int TopRow { get; }`: The row at the top of the view, as last presented or as `ShowAtTop` asked: a reader's "Line 1,234". Read it in render; the list's `moved` message comes when it changes.
- `float TopWithin { get; }`: How far into `ListRows.TopRow` the view starts, in logical px.
- `double Total { get; }`: All the rows' height, gaps not counted.
- `int Version { get; private set; }`: Changes whenever rows come or go.
- `void Add(int count = 1)`: Adds `count` rows at the end (new messages).
- `float HeightOf(int row)`: Row `row`'s height: measured, or the estimate until then.
- `void Insert(int at, int count)`: Inserts `count` rows before row `at` (0: older history at the top).
- `bool IsMeasured(int row)`: Whether row `row` has been laid out and measured.
- `void Remove(int at, int count)`: Removes `count` rows from row `at`.
- `void Reset(int count)`: Forgets every row and its height and starts again with `count` rows (another chat).
- `int RowAt(double y, double gap = 0)`: The row at `y` (from the top of the first row) with `gap` between rows: the last row whose top is at or above it.
- `void ShowAtTop(int row, float within = 0)`: Puts `row` at the top of the view, `within` px into it, when the list is next laid out: go to a line with three of context above it by asking for the line three before. Near the end the list stops at its end, as a scroller does. Call it from a command.
- `double TopOf(int row)`: The height of the rows before `row`, gaps not counted: a double, as a document of millions of rows is further down than a float counts whole pixels.
