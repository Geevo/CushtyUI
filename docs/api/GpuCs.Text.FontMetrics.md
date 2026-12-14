# FontMetrics

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Readonly struct: Vertical metrics in logical pixels at a given size. `FontMetrics.Descent` is positive (below the baseline).

- `FontMetrics(float Ascent, float Descent, float LineGap)`: Vertical metrics in logical pixels at a given size. `FontMetrics.Descent` is positive (below the baseline).
- `float Ascent { get; init; }`
- `float Descent { get; init; }`
- `float LineGap { get; init; }`
- `float LineHeight { get; }`
- `void Deconstruct(out float Ascent, out float Descent, out float LineGap)`
