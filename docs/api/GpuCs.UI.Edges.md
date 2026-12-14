# Edges

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: Insets in logical pixels: `padding: 12`, `padding: (32, 28)` for left and right then top and bottom, or each side, `padding: new Edges(Top: 8)` or `padding: (0, 8, 0, 0)` as left, top, right, bottom.

- `Edges(float Left = 0, float Top = 0, float Right = 0, float Bottom = 0)`: Insets in logical pixels: `padding: 12`, `padding: (32, 28)` for left and right then top and bottom, or each side, `padding: new Edges(Top: 8)` or `padding: (0, 8, 0, 0)` as left, top, right, bottom.
- `float Bottom { get; init; }`
- `float Horizontal { get; }`
- `float Left { get; init; }`
- `float Right { get; init; }`
- `float Top { get; init; }`
- `float Vertical { get; }`
- `static Edges All(float size)`
- `void Deconstruct(out float Left, out float Top, out float Right, out float Bottom)`
- `static Edges Symmetric(float horizontal, float vertical)`
