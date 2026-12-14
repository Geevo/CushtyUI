# VirtualWindow.Rows

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Struct: Walks a `VirtualWindow`'s rows in order; a struct, so a `foreach` allocates nothing.

- `readonly int Current { get; }`: The row the walk is on.
- `bool MoveNext()`: Moves to the next row, false past the last.
