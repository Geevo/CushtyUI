# ImageEntry

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Readonly struct: Where one mip level of an image lives in the image atlas (texels).

- `ImageEntry(int X, int Y, int Width, int Height)`: Where one mip level of an image lives in the image atlas (texels).
- `int Height { get; init; }`
- `int Width { get; init; }`
- `int X { get; init; }`
- `int Y { get; init; }`
- `void Deconstruct(out int X, out int Y, out int Width, out int Height)`
