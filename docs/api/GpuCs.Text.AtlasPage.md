# AtlasPage

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Sealed class: One shelf-packed CPU-side atlas texture with a dirty region for upload. Grows by doubling up to `AtlasPage.MaxSize`.

- `int BytesPerPixel { get; }`: 1 for R8 coverage, 4 for premultiplied BGRA colour.
- `int MaxSize { get; }`
- `byte[] Pixels { get; private set; }`: Row-major texels, `AtlasPage.Size`² × `AtlasPage.BytesPerPixel` bytes.
- `int Size { get; private set; }`: Width and height in texels.
- `int UsedHeight { get; }`: Rows from the top that hold glyphs; everything below is still zero. A fresh texture needs only these rows (GPU textures start zeroed), not the whole page.
- `int Version { get; private set; }`: Changes when the page is resized or cleared: the GPU texture must be recreated and its used rows (`AtlasPage.UsedHeight`) uploaded.
- `bool TryTakeDirty(out int x, out int y, out int width, out int height)`: Returns the region changed since the last call (texel rect), if any.
