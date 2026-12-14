# LayerSpan

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Scene](GpuCs.Scene.md). Readonly struct: A group drawn into a texture of its own: quads [`LayerSpan.Start`, `LayerSpan.End`) draw into it, and quad `LayerSpan.End` (`QuadPrimitive.KindLayer`) draws it.

- `LayerSpan(int Start, int End)`: A group drawn into a texture of its own: quads [`LayerSpan.Start`, `LayerSpan.End`) draw into it, and quad `LayerSpan.End` (`QuadPrimitive.KindLayer`) draws it.
- `int End { get; init; }`
- `int Start { get; init; }`
- `void Deconstruct(out int Start, out int End)`
