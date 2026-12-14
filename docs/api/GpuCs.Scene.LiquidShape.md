# LiquidShape

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Scene](GpuCs.Scene.md). Struct: One shape of a liquid group (`QuadPrimitive.KindLiquid`), uploaded to the GPU as is (48 bytes). Lengths are logical px.

- `Vector4 Fill`: Straight RGBA: the shape's fill (a glass group's tint).
- `Vector4 Params`: x: corner radius. y: opacity. z, w: unused.
- `Vector4 Rect`: x, y, width, height.
- `static int SizeInBytes = 48`
