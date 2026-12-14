# GlyphEntry

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Readonly struct: Where a rasterized glyph lives in the atlas. Empty glyphs (spaces) have zero size. Colour glyphs (`GlyphEntry.Color`) live in the colour page (premultiplied BGRA), the rest in the coverage page. `GlyphEntry.Scale` is the pixels asked for per texel: 1, or more for a glyph too big for its page, drawn from a smaller raster scaled up.

- `GlyphEntry(ushort X, ushort Y, ushort Width, ushort Height, short Left, short Top, bool Color = false, float Scale = 1)`: Where a rasterized glyph lives in the atlas. Empty glyphs (spaces) have zero size. Colour glyphs (`GlyphEntry.Color`) live in the colour page (premultiplied BGRA), the rest in the coverage page. `GlyphEntry.Scale` is the pixels asked for per texel: 1, or more for a glyph too big for its page, drawn from a smaller raster scaled up.
- `bool Color { get; init; }`
- `ushort Height { get; init; }`
- `short Left { get; init; }`
- `float Scale { get; init; }`
- `short Top { get; init; }`
- `ushort Width { get; init; }`
- `ushort X { get; init; }`
- `ushort Y { get; init; }`
- `void Deconstruct(out ushort X, out ushort Y, out ushort Width, out ushort Height, out short Left, out short Top, out bool Color, out float Scale)`
