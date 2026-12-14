# DecorationMetrics

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Readonly struct: Underline and strikethrough position and thickness in logical px (offsets are below the baseline when positive).

- `DecorationMetrics(float UnderlineOffset, float UnderlineThickness, float StrikeOffset, float StrikeThickness)`: Underline and strikethrough position and thickness in logical px (offsets are below the baseline when positive).
- `float StrikeOffset { get; init; }`
- `float StrikeThickness { get; init; }`
- `float UnderlineOffset { get; init; }`
- `float UnderlineThickness { get; init; }`
- `static DecorationMetrics Approximate(float size)`: Common proportions when the font has none.
- `void Deconstruct(out float UnderlineOffset, out float UnderlineThickness, out float StrikeOffset, out float StrikeThickness)`
