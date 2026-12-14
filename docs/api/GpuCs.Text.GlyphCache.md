# GlyphCache

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Sealed class: Render-thread glyph cache: rasterizes on first use into CPU-side atlases (shelf packed) and tracks the dirty regions for upload. Coverage glyphs go to an R8 page; colour glyphs (emoji) to a BGRA page that is created on the first colour glyph. Memory is bounded: pages grow by doubling up to their maximum, then both are cleared and refilled from what is on screen.

- `GlyphCache(IGlyphRasterizer rasterizer, int initialSize = 512, int maxSize = 4096, int colorInitialSize = 256, int colorMaxSize = 2048)`: Render-thread glyph cache: rasterizes on first use into CPU-side atlases (shelf packed) and tracks the dirty regions for upload. Coverage glyphs go to an R8 page; colour glyphs (emoji) to a BGRA page that is created on the first colour glyph. Memory is bounded: pages grow by doubling up to their maximum, then both are cleared and refilled from what is on screen.
- `AtlasPage? Color { get; private set; }`: The premultiplied BGRA page, or null before the first colour glyph.
- `int GlyphCount { get; }`
- `AtlasPage Gray { get; }`: The R8 coverage page.
- `int Growths { get; }`: Times a lookup table or the path rasterizer's buffers grew: new high-water marks, each allocating once (more sizes of a glyph or icon seen while a scale animates, a bigger icon).
- `int MaxSize { get; }`
- `int Oversized { get; private set; }`: Glyphs and paths larger than their page's maximum size, drawn from a smaller raster scaled up (or not at all where even that didn't fit).
- `int PathCount { get; }`: Vector paths rasterized and cached (one per path and size).
- `byte[] Pixels { get; }`: Row-major R8 coverage, `GlyphCache.Size`² bytes.
- `int Resets { get; private set; }`: Times a page was full at its maximum size and both were cleared.
- `int Size { get; }`: Coverage atlas width and height in texels.
- `static int SubpixelBins = 4`: Horizontal subpixel positions per physical pixel.
- `int Version { get; }`: Changes when the coverage atlas is resized or cleared.
- `GlyphEntry Get(FontId font, uint glyph, float pixelSize, int bin)`: Looks up or rasterizes a glyph. `pixelSize` is the physical font size.
- `GlyphEntry GetPath(int pathId, float scale, float extent = 0)`: Looks up or rasterizes a `VectorPath` at `scale` physical px per view-box unit into the coverage page. The entry's Left and -Top are the bitmap's offset from the view box's origin in pixels. An unknown path or one that draws nothing gives an empty entry. The scale is rounded so the bitmap comes out within a quarter of a pixel of its size: `extent` is the larger side of the path's view box, a big one rounded in finer steps than a 24-unit icon (0 for steps of 1/64).
- `bool TryTakeDirty(out int x, out int y, out int width, out int height)`: Returns the coverage page's region changed since the last call (texel rect), if any.
