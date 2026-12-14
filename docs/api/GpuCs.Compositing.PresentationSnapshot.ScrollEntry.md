# PresentationSnapshot.ScrollEntry

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Compositing](GpuCs.Compositing.md). Readonly struct: Presented scroll offset of a scroll container (logical px).

- `ScrollEntry(int Id, Vector2 Offset)`: Presented scroll offset of a scroll container (logical px).
- `int Id { get; init; }`
- `Vector2 Offset { get; init; }`
- `void Deconstruct(out int Id, out Vector2 Offset)`
