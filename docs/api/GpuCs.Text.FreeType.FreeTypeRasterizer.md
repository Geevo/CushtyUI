# FreeTypeRasterizer

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text.FreeType](GpuCs.Text.FreeType.md). Sealed class: FreeType rasterization (light hinting, 8-bit coverage, subpixel pen offsets). One instance per thread.

- `int Growths { get; }`
- `void Dispose()`
- `bool TryRasterize(FontId font, uint glyph, float pixelSize, float subpixelX, out GlyphImage image)`
