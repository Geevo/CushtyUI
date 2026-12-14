# GpuCs.Scene

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

- [GlassPrimitive](GpuCs.Scene.GlassPrimitive.md), struct: The look of a glass quad (`QuadPrimitive.KindGlass`), uploaded to the GPU as is (80 bytes).
- [LayerSpan](GpuCs.Scene.LayerSpan.md), readonly struct: A group drawn into a texture of its own: quads [`LayerSpan.Start`, `LayerSpan.End`) draw into it, and quad `LayerSpan.End` (`QuadPrimitive.KindLayer`) draws it.
- [LiquidShape](GpuCs.Scene.LiquidShape.md), struct: One shape of a liquid group (`QuadPrimitive.KindLiquid`), uploaded to the GPU as is (48 bytes).
- [QuadPrimitive](GpuCs.Scene.QuadPrimitive.md), struct: A rounded, optionally bordered rectangle.
- [Scene](GpuCs.Scene.Scene.md), sealed class: The flat, ordered list of primitives produced for one frame.
- [TransformPrimitive](GpuCs.Scene.TransformPrimitive.md), struct: A transform quads are drawn through (uploaded to the GPU as is, 48 bytes).
