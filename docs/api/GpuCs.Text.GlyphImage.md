# GlyphImage

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Readonly struct: A bitmap produced by a rasterizer, valid until its next call: 8-bit coverage, or for colour glyphs (`GlyphImage.Color`) premultiplied BGRA, 4 bytes a pixel.

- `GlyphImage(ReadOnlySpan<byte> pixels, int width, int height, int pitch, int left, int top, bool color = false)`
- `bool Color`: Premultiplied BGRA (emoji) rather than coverage.
- `int Height`
- `int Left`: Offset from the pen position to the bitmap's left edge (physical px).
- `int Pitch`
- `ReadOnlySpan<byte> Pixels`
- `int Top`: Offset from the baseline up to the bitmap's top edge (physical px).
- `int Width`
