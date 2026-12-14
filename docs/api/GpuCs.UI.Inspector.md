# Inspector

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class, from `UiApp<InspectorMsg>`: A window that shows another window's elements: their tree, and for the one picked, what it is, where it is, how it is laid out and painted, and the app's line that described it. Ctrl+Shift+I opens it on any `UiApp` (and closes it). Pick, then point at the app: what's under the pointer is outlined and shown here, and a click keeps it. Picking a row here outlines its element there.

- `IReadOnlyList<(string Name, string Value)> Details { get; }`: What the details pane shows for the selected element, as name and value pairs.
- `string Filter { get; set; }`: The filter typed over the tree: only rows that match it, or lead to one, show. Empty shows all.
- `int Hovered { get; }`: The element the pointer is over in the tree, outlined in the window, or -1.
- `static int OpenDepth = 4`: Rows deeper than this start closed.
- `IReadOnlyList<(int Id, string Label)> Path { get; }`: The elements the selected one is in, from the window's root down, as the path above its details.
- `bool Picking { get; private set; }`: Pointing at the inspected window picks what's under the pointer; a click there keeps it and stops.
- `int RowCount { get; }`: The rows the tree shows now.
- `ReadOnlySpan<int> RowIds { get; }`: The element ids of the rows, in order.
- `int Selected { get; }`: The element shown (an `ElementInfo.Id`), or -1.
- `bool ShowParts { get; set; }`: Whether a control's own parts (a button's icon, a slider's track) have rows; off, they're counted on the control's row ("+2 parts") but for those on the way to the selection.
- `string? Source { get; }`: The selected element's source line (`file:line`, short), or its nearest ancestor's, or null.
- `void OnClosed(UiContext ui)`
- `void Select(int id)`: Picks `id`: its rows open down to it, it is selected, shown and outlined.
