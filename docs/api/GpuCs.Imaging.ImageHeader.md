# ImageHeader

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Static class: An image's size read from its header, before anything decodes it, so a file that states a size past `ImageHeader.MaxPixels` is refused before a decoder asks for the memory: a 20,000 px PNG square compresses to a few kB and would decode to 1.6 GB, and `<svg width="100000" height="100000">` asks nanosvg for a 40 GB raster. Reads PNG, JPEG, GIF, WebP, BMP, QOI and SVG, the formats gpu-cs's SDL3_image loads.

- `long MaxPixels = 67108864`: 64 million pixels, 256 MB of RGBA, a 8,192 px square: past this an image is refused, w * h * 4 being past an int's reach long before a picture anyone shows.
- `bool IsSvg(ReadOnlySpan<byte> data)`: Whether `data` is SVG as SDL3_image tells it: no raster signature, and `<svg` in its first 4,095 bytes before any zero byte.
- `bool TooLarge(long width, long height, out string? error)`: Whether a size is past what an image is let be, and if so the error that says so.
- `bool TryReadSize(ReadOnlySpan<byte> data, out long width, out long height)`: The width and height `data`'s header states, an SVG's in px at 96 dpi rounded up. False when the format isn't one of those read or the header is cut short, and for an SVG that states neither its size nor a viewBox, which nanosvg sizes by its drawing.
