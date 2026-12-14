# ImageDiff

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Diagnostics](GpuCs.Diagnostics.md). Readonly struct: Result of comparing two images with a per-channel tolerance.

- `ImageDiff(bool SameSize, int MaxDelta, int PixelsOverTolerance, int FirstX, int FirstY)`: Result of comparing two images with a per-channel tolerance.
- `int FirstX { get; init; }`
- `int FirstY { get; init; }`
- `int MaxDelta { get; init; }`
- `int PixelsOverTolerance { get; init; }`
- `bool SameSize { get; init; }`
- `bool Within { get; }`
- `static ImageDiff Compare(RgbaImage expected, RgbaImage actual, int tolerance, RgbaImage? diffOut = null)`: Compares per channel; a pixel is over tolerance if any channel differs by more than `tolerance`.
- `void Deconstruct(out bool SameSize, out int MaxDelta, out int PixelsOverTolerance, out int FirstX, out int FirstY)`
