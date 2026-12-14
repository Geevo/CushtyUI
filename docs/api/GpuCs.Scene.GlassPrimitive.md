# GlassPrimitive

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Scene](GpuCs.Scene.md). Struct: The look of a glass quad (`QuadPrimitive.KindGlass`), uploaded to the GPU as is (80 bytes). Its tint is the quad's `QuadPrimitive.Background`; lengths are logical px.

- `Vector4 Lens`: Blur (Gaussian sigma of the backdrop), lens depth (how far in the edge reads), lens width (the band along the edge that bends), chroma (0..1, how far the colour channels split in the lens).
- `Vector4 Look`: x: saturation of the backdrop (1 = as is). y: minimum contrast ratio against `GlassPrimitive.Text` (0 = none). z: set by the renderer (the backdrop layer). w: magnification (how far the middle of the glass reads towards its own middle, as a fraction of the distance from it).
- `Vector4 Rim`: Rim light colour (straight RGBA; alpha is its strength).
- `static int SizeInBytes = 80`
- `Vector4 Surface`: x: haze (0..1, how far the backdrop is veiled towards the rim colour, as frosted glass is milky). y: texture (how far, in logical px, a rough surface bends what is behind). z: texture scale (logical px between its bumps). w: grain (0..1, the strength of the fine static noise of a matt surface).
- `Vector4 Text`: The colour of text drawn on the glass (straight RGBA), for the contrast minimum.
