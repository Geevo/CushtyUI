# TreeRow

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: One visible row of a `TreeView`: the app flattens its hierarchy into these, in order, leaving out the children of closed nodes.

- `TreeRow(string Label, int Depth = 0, bool HasChildren = false, bool Expanded = false, VectorPath? Icon = null, int Id = -1, string? Detail = null, ColorF? IconColor = null)`: One visible row of a `TreeView`: the app flattens its hierarchy into these, in order, leaving out the children of closed nodes.
- `int Depth { get; init; }`: 0 for a top-level row, 1 for its children, and so on.
- `string? Detail { get; init; }`: Shown after the label in the muted text colour, cut short first when the row is narrow: a size, a count, where it came from. Not part of what typing finds the row by.
- `bool Expanded { get; init; }`: It is open: its children follow it.
- `bool HasChildren { get; init; }`: It can be opened: it shows a chevron.
- `VectorPath? Icon { get; init; }`: Drawn before the label, in `IconColor`.
- `ColorF? IconColor { get; init; }`: The icon's colour, the theme's muted text where null: an editor's file tree colours a file's icon by its kind.
- `int Id { get; init; }`: The app's id for the node, the same on every flattening and unique in the tree (or -1 for every row: rows are then matched by position). With ids, rows move to their new places when a node opens or closes.
- `string Label { get; init; }`: What the row says (and what typing finds it by).
- `void Deconstruct(out string Label, out int Depth, out bool HasChildren, out bool Expanded, out VectorPath? Icon, out int Id, out string? Detail, out ColorF? IconColor)`
