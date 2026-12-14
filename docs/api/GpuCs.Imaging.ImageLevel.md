# ImageLevel

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Sealed class: One level of an image's mip chain: premultiplied RGBA, rows top to bottom.

- `ImageLevel(int width, int height, byte[] pixels)`: One level of an image's mip chain: premultiplied RGBA, rows top to bottom.
- `int Height { get; }`
- `byte[] Pixels { get; }`
- `int Width { get; }`
