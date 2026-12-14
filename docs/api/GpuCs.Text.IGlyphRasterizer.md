# IGlyphRasterizer

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Interface: Rasterizes glyphs at physical pixel sizes (render thread).

- `int Growths { get; }`: Times the rasterizer's own buffers or per-font tables grew: new high-water marks, each allocating once.
- `bool TryRasterize(FontId font, uint glyph, float pixelSize, float subpixelX, out GlyphImage image)`
