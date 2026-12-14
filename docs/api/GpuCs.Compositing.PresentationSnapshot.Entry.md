# PresentationSnapshot.Entry

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Compositing](GpuCs.Compositing.md). Readonly struct: A presented visual. `Entry.Bounds` is where layout and scrolling put it; with a `Entry.Transform` (index into the snapshot's transforms, 0 = none) it is drawn through that transform, and `Entry.Clip` is in the same untransformed space.

- `Entry(int Id, RectF Bounds, float Opacity, RectF Clip, int Transform = 0)`: A presented visual. `Entry.Bounds` is where layout and scrolling put it; with a `Entry.Transform` (index into the snapshot's transforms, 0 = none) it is drawn through that transform, and `Entry.Clip` is in the same untransformed space.
- `RectF Bounds { get; init; }`
- `RectF Clip { get; init; }`
- `int Id { get; init; }`
- `float Opacity { get; init; }`
- `int Transform { get; init; }`
- `void Deconstruct(out int Id, out RectF Bounds, out float Opacity, out RectF Clip, out int Transform)`
