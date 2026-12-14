# RgbaImage

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Diagnostics](GpuCs.Diagnostics.md). Sealed class: An 8-bit RGBA image: rows top to bottom, 4 bytes per pixel.

- `RgbaImage(int width, int height)`
- `int Height { get; }`
- `byte[] Pixels { get; }`
- `int Width { get; }`
- `Span<byte> Pixel(int x, int y)`
