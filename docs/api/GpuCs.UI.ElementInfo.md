# ElementInfo

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: One element of a window's tree as an inspector shows it. `ElementInfo.Id` is the element's place in the tree (stable while it lives; its visual is `Id + 1`). `ElementInfo.SourceFile` and `ElementInfo.SourceLine` are the app's call that described it and `ElementInfo.SourceMember` the method it was in; a control's inner parts have none (their nearest ancestor with one says where). `ElementInfo.TextWidth` and `ElementInfo.TextHeight` are what its text takes laid out (its widest line and all its lines), 0 without text, and `ElementInfo.TextAlign` where its lines sit across its box.

- `ElementInfo(int Id, int Parent, int Depth, long Key, string Kind, RectF Bounds, LayoutStyle Layout, PaintStyle Paint, Role Role, string? Label, string? Text, string? Tooltip, ElementFlags Flags, string? SourceFile, int SourceLine, string? SourceMember, float TextWidth = 0, float TextHeight = 0, float FontSize = 0, RectF LayoutBounds = default(RectF), TextAlign TextAlign = Start, KeyChord Shortcut = default(KeyChord))`: One element of a window's tree as an inspector shows it. `ElementInfo.Id` is the element's place in the tree (stable while it lives; its visual is `Id + 1`). `ElementInfo.SourceFile` and `ElementInfo.SourceLine` are the app's call that described it and `ElementInfo.SourceMember` the method it was in; a control's inner parts have none (their nearest ancestor with one says where). `ElementInfo.TextWidth` and `ElementInfo.TextHeight` are what its text takes laid out (its widest line and all its lines), 0 without text, and `ElementInfo.TextAlign` where its lines sit across its box.
- `RectF Bounds { get; init; }`
- `int Depth { get; init; }`
- `ElementFlags Flags { get; init; }`
- `float FontSize { get; init; }`
- `int Id { get; init; }`
- `long Key { get; init; }`
- `string KeyText { get; }`: The element's key as described: `#3` for `Key(3)`, `#3L` for a long, `"…"` for a string (only its hash is kept), empty when it has none (it is matched by its place among its siblings).
- `string Kind { get; init; }`
- `string? Label { get; init; }`
- `LayoutStyle Layout { get; init; }`
- `RectF LayoutBounds { get; init; }`
- `PaintStyle Paint { get; init; }`
- `int Parent { get; init; }`
- `Role Role { get; init; }`
- `KeyChord Shortcut { get; init; }`
- `string? SourceFile { get; init; }`
- `int SourceLine { get; init; }`
- `string? SourceMember { get; init; }`
- `string? SourceShort { get; }`: The source file as shown: relative to the folder above the framework's `src` when it's in it.
- `string? Text { get; init; }`
- `TextAlign TextAlign { get; init; }`
- `float TextHeight { get; init; }`
- `float TextWidth { get; init; }`
- `string? Tooltip { get; init; }`
- `void Deconstruct(out int Id, out int Parent, out int Depth, out long Key, out string Kind, out RectF Bounds, out LayoutStyle Layout, out PaintStyle Paint, out Role Role, out string? Label, out string? Text, out string? Tooltip, out ElementFlags Flags, out string? SourceFile, out int SourceLine, out string? SourceMember, out float TextWidth, out float TextHeight, out float FontSize, out RectF LayoutBounds, out TextAlign TextAlign, out KeyChord Shortcut)`
