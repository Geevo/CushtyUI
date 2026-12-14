# ISemanticTree

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Interface: Something that can describe its elements as a semantic tree (an `ElementTree`).

- `int FocusedVisualId { get; }`: Visual id of the keyboard-focused element, or -1.
- `long SemanticVersion { get; }`: Changes whenever the tree may describe itself differently: a render, a focus move, a caret or selection move. Presented bounds can move (scrolling, motion) without it changing.
- `IReadOnlyList<SemanticNode> GetSemantics()`: The semantic tree in pre-order, window first. Allocates: for tools, tests and accessibility, not per frame.
- `uint Identity(int visualId)`: Which element a visual id is now, 0 if none (or if the tree doesn't say): a visual id is used again once its element is gone, so two elements at one id, one after the other, have different numbers.
- `bool TryGetBounds(ReadOnlySpan<int> visualIds, Span<RectF> bounds)`: Where each of these elements is now, as `SemanticNode.Bounds` would say, without describing the tree: presented bounds move with scrolling and motion while `ISemanticTree.SemanticVersion` stays. An element that is gone keeps what `bounds` held. False when the tree can't say. Allocates nothing once its buffers have grown, so a bridge can follow scrolling each frame.
