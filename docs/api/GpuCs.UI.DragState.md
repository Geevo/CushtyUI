# DragState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: The drag in progress, if any: an element made `Draggable` being moved inside the app, or files or text being dragged in from another app. Read it in `Render` (to draw a preview, a target's highlight or an insertion line) and in `Update` while a drop message is handled. The host fills it in; one instance is reused, so reading it allocates nothing.

- `DragState()`
- `bool Active { get; internal set; }`: A drag is in progress (or its drop is being handled).
- `DragAxis Axis { get; internal set; }`: The way the source moves: `Draggable(payload, axis)`.
- `bool Dropped { get; internal set; }`: True while `Update` handles the drop message; the other properties describe the drop.
- `bool External { get; internal set; }`: Dragged in from another app (files or text) rather than from an element in this window.
- `IReadOnlyList<string> Files { get; }`: Files dropped from another app (paths), while their drop message is handled.
- `Vector2 Grab { get; internal set; }`: Where in the source the pointer pressed (from its top-left corner): a preview drawn at `Point - Grab` stays under the same spot.
- `bool InUpperHalf { get; }`: The pointer is in the upper half of the target: an item dropped on a row goes before it.
- `bool OverTarget { get; internal set; }`: A drop target (`OnDrop`, or `OnFileDrop` for external drags) is under the pointer.
- `long Payload { get; internal set; }`: The source's `Draggable` payload (in-app drags).
- `Vector2 Point { get; internal set; }`: The pointer, in window logical px. For a source made `Draggable(payload, axis)`, the pointer held on that axis through the press and inside the source's parent.
- `int Slot { get; internal set; }`: Where the dragged item would land among the target's `Draggable` children, for reordering: 0 before the first, their count after the last. The slot whose place is nearest the dragged item's leading edge, along the target's direction, with the children laid out as if the `DropGap` weren't there, so the gap moving doesn't move the slot. The dragged item itself is best left out of the target while it is dragged. -1 when not over a target. A target that wraps is read as one line.
- `Vector2 SourceSize { get; internal set; }`: The source's size as presented when the drag started.
- `Vector2 TargetPoint { get; internal set; }`: The pointer relative to the target's top-left corner as presented (scrolling included).
- `Vector2 TargetSize { get; internal set; }`: The target's presented size.
- `string? Text { get; internal set; }`: Text dropped from another app, while its drop message is handled (null if none).
- `int TextIndex { get; internal set; }`: Where in the text field under the pointer the drop lands, as an index into its text, its wrapping and scrolling counted: what's dropped on a field goes in there rather than at its caret. -1 when the pointer isn't over a text field that is, or is inside, the drop target.
