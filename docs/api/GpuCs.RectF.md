# RectF

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs](GpuCs.md). Readonly struct: Axis-aligned rectangle in logical (DPI-independent) pixels.

- `RectF(float X, float Y, float Width, float Height)`: Axis-aligned rectangle in logical (DPI-independent) pixels.
- `float Bottom { get; }`
- `Vector2 Center { get; }`
- `float Height { get; init; }`
- `static RectF Infinite { get; }`
- `bool IsEmpty { get; }`
- `float Right { get; }`
- `float Width { get; init; }`
- `float X { get; init; }`
- `float Y { get; init; }`
- `bool Contains(float px, float py)`
- `void Deconstruct(out float X, out float Y, out float Width, out float Height)`
- `static RectF FromCenter(float cx, float cy, float width, float height)`
- `RectF Intersect(RectF other)`
- `bool Intersects(RectF other)`
- `RectF Offset(float dx, float dy)`
- `RectF Union(RectF other)`: The smallest rect covering both.
