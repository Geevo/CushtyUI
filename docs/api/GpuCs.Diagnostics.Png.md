# Png

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Diagnostics](GpuCs.Diagnostics.md). Static class: Minimal PNG encoder and decoder for test images (8-bit RGBA and RGB, non-interlaced), built on the runtime's zlib: no native dependency. Not for arbitrary PNGs: palette, 16-bit and interlaced images are rejected.

- `RgbaImage Load(string path)`
- `RgbaImage Read(Stream input)`
- `void Save(RgbaImage image, string path)`
- `void Write(RgbaImage image, Stream output)`
