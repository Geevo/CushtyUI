# Reorder

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Static class: Moving an item to the slot a drag dropped it in (`DragState.Slot`), or a keyboard step.

- `void Move<T>(List<T> items, int from, int to)`: Moves the item at `from` so it ends up at `to` (clamped), the others keeping their order.
- `void Move<T>(Span<T> items, int from, int to)`: Moves the item at `from` so it ends up at `to` (clamped), the others keeping their order.
