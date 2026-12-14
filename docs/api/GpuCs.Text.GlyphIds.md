# GlyphIds

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Static class: Packing of a fallback font into a glyph id (OpenType glyph ids are 16-bit).

- `FontId Font(uint packed, FontId runFont)`: The font a packed glyph is drawn with: its fallback font, else the run's font.
- `uint Glyph(uint packed)`
- `uint Pack(uint glyph, FontId font, FontId runFont)`
