# ShapedGlyph

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Struct: One shaped glyph of a paragraph, in logical (reading) order. `ShapedGlyph.X` is the logical pen position plus `ShapedGlyph.OffsetX`, in logical px.

- `float Advance`
- `int Cluster`: UTF-16 index of the first character this glyph came from.
- `uint Glyph`: Glyph index in the low 16 bits. The high 16 bits are 0 for the run's font, or the `FontId` + 1 of a fallback font (see `GlyphIds`).
- `byte Level`: Bidi embedding level: even = left-to-right, odd = right-to-left.
- `float OffsetX`: Horizontal offset from the pen (marks), already included in `ShapedGlyph.X`.
- `float X`
- `float Y`
