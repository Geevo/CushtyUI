# VirtualWindow

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: Rows of a virtualised list to describe in this pass: indices [First, End), with the list's current pixel `VirtualWindow.ScrollOffset` and `VirtualWindow.ViewportSize` for syncing overlays. A `foreach` walks them, and allocates nothing: `foreach (int row in list.RowsOnScreen) { ... }`.

- `VirtualWindow(int First, int End, float ScrollOffset = 0, float ViewportSize = 0)`: Rows of a virtualised list to describe in this pass: indices [First, End), with the list's current pixel `VirtualWindow.ScrollOffset` and `VirtualWindow.ViewportSize` for syncing overlays. A `foreach` walks them, and allocates nothing: `foreach (int row in list.RowsOnScreen) { ... }`.
- `int End { get; init; }`
- `int First { get; init; }`
- `float ScrollOffset { get; init; }`
- `float ViewportSize { get; init; }`
- `void Deconstruct(out int First, out int End, out float ScrollOffset, out float ViewportSize)`
- `VirtualWindow.Rows GetEnumerator()`: The rows from `VirtualWindow.First` to `VirtualWindow.End` - 1, for a `foreach`.
