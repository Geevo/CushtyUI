# Transform2D

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: A 2D transform drawn on an element and its subtree, without affecting layout (CSS transform): scaled and rotated about the origin (fractions of the element's size, 0.5 = centre), then translated, all in logical px and degrees (clockwise). Nested transforms compose.

- `Transform2D(float TranslateX, float TranslateY, float ScaleX, float ScaleY, float Rotate, float OriginX = 0.5, float OriginY = 0.5)`: A 2D transform drawn on an element and its subtree, without affecting layout (CSS transform): scaled and rotated about the origin (fractions of the element's size, 0.5 = centre), then translated, all in logical px and degrees (clockwise). Nested transforms compose.
- `static Transform2D Identity { get; }`
- `bool IsIdentity { get; }`
- `float OriginX { get; init; }`
- `float OriginY { get; init; }`
- `float Rotate { get; init; }`
- `float ScaleX { get; init; }`
- `float ScaleY { get; init; }`
- `float TranslateX { get; init; }`
- `float TranslateY { get; init; }`
- `void Deconstruct(out float TranslateX, out float TranslateY, out float ScaleX, out float ScaleY, out float Rotate, out float OriginX, out float OriginY)`
