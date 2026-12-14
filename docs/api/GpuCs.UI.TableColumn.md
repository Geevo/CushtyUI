# TableColumn

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: A column of a `Table`.

- `TableColumn(string Header, float Width = 120, float MinWidth = 40, bool Sortable = true, TextAlign Align = Start, float Share = 0, string? Tooltip = null)`: A column of a `Table`.
- `TextAlign Align { get; init; }`: How its cells' text is aligned (numbers read best at the end).
- `string Header { get; init; }`: The column's title.
- `float MinWidth { get; init; }`: The narrowest the user can make it.
- `float Share { get; init; }`: Takes this share of the room the columns leave in a table wider than they add up to, as `Grow`: a Name column with `Share: 1` fills a card's width and the rest keep theirs.
- `bool Sortable { get; init; }`: Clicking the title asks to sort by it.
- `string? Tooltip { get; init; }`: What the header's tooltip says: by default "Sort by {Header}" for a sortable column and nothing for another; `""` for none.
- `float Width { get; init; }`: Its starting width in logical px (the user can drag it wider or narrower).
- `void Deconstruct(out string Header, out float Width, out float MinWidth, out bool Sortable, out TextAlign Align, out float Share, out string? Tooltip)`
