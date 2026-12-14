# SemanticNode

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Record: One element of the semantic tree: what it is, what it is called, its state and where it is on screen.

- `SemanticNode(int VisualId, int Parent, int Depth, Role Role, string Name, string? Value, SemanticState State, RectF Bounds, float Opacity, int? Key, double Min = 0, double Max = 0, double Step = 0, int Caret = -1, int Anchor = -1)`: One element of the semantic tree: what it is, what it is called, its state and where it is on screen.
- `int Anchor { get; init; }`: A text field's selection anchor (the selection runs between it and the caret), or -1.
- `RectF Bounds { get; init; }`: Presented rect in logical px (after scrolling and motion), clipped to what is visible.
- `int Caret { get; init; }`: A text field's caret (UTF-16 index into `SemanticNode.Value`), or -1.
- `int Depth { get; init; }`: Depth in the semantic tree (the window is 0).
- `int DescribedBy { get; init; }`: Visual id of the element whose text describes this one (`DescribedBy()`), or 0.
- `string Description { get; init; }`: What a screen reader says after the name: `Description()`, a `DescribedBy()` element's text, or a tooltip.
- `int? Key { get; init; }`: The element's integer key, if it was given one.
- `int LabelledBy { get; init; }`: Visual id of the element whose text names this one (`LabelledBy()`), or 0.
- `int Level { get; init; }`: A tree item's level, 1 at the top, or a heading's, 1 to 6; 0 for anything else.
- `int LinkEnd { get; init; }`: A link's end (exclusive) in its paragraph's text.
- `int LinkStart { get; init; }`: A link's characters in its paragraph's text (its parent's name): UTF-16 start, or -1 when not a link.
- `double Max { get; init; }`: A slider's maximum.
- `double Min { get; init; }`: A slider's minimum.
- `bool MultiLine { get; init; }`: Text that holds several lines (a rich-text editor); a text field otherwise holds one.
- `string Name { get; init; }`: The label, the text, or for a text field the placeholder; "" if none.
- `double Number { get; init; }`: The value as a number when `SemanticNode.Value` may not read as one: words (`ValueText`), or a number field's text being typed, which holds its last value meanwhile; NaN otherwise.
- `float Opacity { get; init; }`: Where its opacity is heading, ancestors included (what hit testing goes by).
- `int Parent { get; init; }`: Index of the parent in the list, or -1 for the window.
- `Role Role { get; init; }`
- `KeyChord Shortcut { get; init; }`: The keyboard shortcut that does what activating it does (`Shortcut()`), or none.
- `SemanticState State { get; init; }`
- `double Step { get; init; }`: A slider's key step.
- `IReadOnlyList<TextAttributeRun>? TextRuns { get; init; }`: A rich-text editor's formatted runs in `SemanticNode.Value`, in order; text between them is plain. Null elsewhere.
- `bool Unnamed { get; }`: A control that a screen reader can't name: it needs text, a `Label()` or a `LabelledBy()`.
- `string? Uri { get; init; }`: A rich-text link's address; null for anything else.
- `string? Value { get; init; }`: A slider's value or a text field's text; null for other roles.
- `int VisualId { get; init; }`: The element's visual id (stable while the element lives).
- `void Deconstruct(out int VisualId, out int Parent, out int Depth, out Role Role, out string Name, out string? Value, out SemanticState State, out RectF Bounds, out float Opacity, out int? Key, out double Min, out double Max, out double Step, out int Caret, out int Anchor)`
- `bool Is(SemanticState state)`
