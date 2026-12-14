# PathRasterizer

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Sealed class: Turns a `VectorPath` into 8-bit coverage with exact-area anti-aliasing (signed area accumulation, as in font-rs): curves are flattened to lines, each line adds its signed area to the cells it crosses, and a running sum gives the winding per pixel. Strokes become the union of a quad per segment plus joins and caps, all wound the same way, filled non-zero. Not thread-safe: one per render thread; its buffers are reused.

- `PathRasterizer()`
- `byte[] Coverage { get; private set; }`: The coverage of the last `Rasterize`, `PathRasterizer.Width` × `PathRasterizer.Height` bytes.
- `int Growths { get; private set; }`: Times a buffer grew (a bigger or more detailed path than any before).
- `int Height { get; }`
- `static float Tolerance = 0.1`: Flattening tolerance in pixels.
- `int Width { get; }`
- `bool Rasterize(VectorPath path, float scale, out int left, out int top)`: Rasterizes `path` scaled by `scale` pixels per view-box unit, with the view box's origin at pixel (0, 0). The bitmap covers only what is drawn: its top-left pixel is (`left`, `top`) in that space. False if nothing is drawn.
