# BoxShadow

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: A drop shadow (CSS box-shadow): offset, blur radius (the Gaussian's sigma is half of it), spread (grows or shrinks the shape) and colour, in logical px. It is drawn behind the element and not under it, so it never shows through a translucent fill. Default: none.

- `BoxShadow(float OffsetX, float OffsetY, float Blur, ColorF Color, float Spread = 0)`: A drop shadow (CSS box-shadow): offset, blur radius (the Gaussian's sigma is half of it), spread (grows or shrinks the shape) and colour, in logical px. It is drawn behind the element and not under it, so it never shows through a translucent fill. Default: none.
- `float Blur { get; init; }`
- `ColorF Color { get; init; }`
- `bool IsNone { get; }`
- `float OffsetX { get; init; }`
- `float OffsetY { get; init; }`
- `float Spread { get; init; }`
- `void Deconstruct(out float OffsetX, out float OffsetY, out float Blur, out ColorF Color, out float Spread)`
