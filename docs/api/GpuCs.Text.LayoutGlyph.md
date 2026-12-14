# LayoutGlyph

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Struct: A glyph positioned relative to its text box: `LayoutGlyph.Y` is the baseline.

- `float Advance`
- `int Cluster`: UTF-16 index of the first character this glyph came from.
- `uint Glyph`
- `byte Level`: Bidi embedding level: odd = right-to-left.
- `float X`
- `float Y`
