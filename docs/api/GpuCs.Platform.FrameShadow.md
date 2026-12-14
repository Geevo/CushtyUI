# FrameShadow

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Readonly struct: One layer of a window's shadow, as CSS's box-shadow has it: an offset, a blur (as a standard deviation), a spread and the alpha of `FrameStyle.ShadowColor`.

- `FrameShadow(float X, float Y, float Sigma, float Spread, float Alpha)`: One layer of a window's shadow, as CSS's box-shadow has it: an offset, a blur (as a standard deviation), a spread and the alpha of `FrameStyle.ShadowColor`.
- `float Alpha { get; init; }`
- `float Sigma { get; init; }`
- `float Spread { get; init; }`
- `float X { get; init; }`
- `float Y { get; init; }`
- `void Deconstruct(out float X, out float Y, out float Sigma, out float Spread, out float Alpha)`
