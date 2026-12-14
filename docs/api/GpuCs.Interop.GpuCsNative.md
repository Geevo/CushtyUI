# GpuCsNative

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Interop](GpuCs.Interop.md). Static class: gpu-cs's own native build as one shared library next to the app (the JIT dev loop and tests): HarfBuzz with harfbuzz-raster, FreeType, SDL3 and SDL3_image. NativeAOT links the same code in instead.

- `string FileName { get; }`
- `bool Linked`: Whether the native build is linked into the executable (NativeAOT with `GpuCsStaticNative`, which sets the `GpuCs.NativeLinked` switch): its libraries are then called directly, never loaded.
- `bool TryLoad(out nint handle)`: Loads the library and returns a handle holding its own reference, as a DllImport resolver's must be.
