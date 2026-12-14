# NoGlyphs

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Sealed class: Rasterizes no glyphs: a `GlyphCache` for vector paths alone when there are no fonts.

- `int Growths { get; }`
- `static NoGlyphs Instance`
- `bool TryRasterize(FontId font, uint glyph, float pixelSize, float subpixelX, out GlyphImage image)`
