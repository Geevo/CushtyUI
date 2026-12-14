# GradientFill

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: A fill that changes across the element, `gradient: GradientFill.Linear(from, to, 90)`: what `.LinearGradient`, `.RadialGradient` and `.Stripes` draw, as a setting.

- `GradientFill(GradientKind Kind, ColorF From, ColorF To, float Angle = 180, float Width = 0)`: A fill that changes across the element, `gradient: GradientFill.Linear(from, to, 90)`: what `.LinearGradient`, `.RadialGradient` and `.Stripes` draw, as a setting.
- `float Angle { get; init; }`
- `ColorF From { get; init; }`
- `GradientKind Kind { get; init; }`
- `ColorF To { get; init; }`
- `float Width { get; init; }`
- `static GradientFill Checker(ColorF first, ColorF second, float size = 8)`: Squares `size` px wide in the two colours in turn from the top left, as behind a transparent image so its clear parts show as clear: `GradientFill.Checker(theme.Hover, ColorF.Transparent, 8)`, CSS's `repeating-conic-gradient(ghost 0 25%, transparent 0 50%) 0 0 / 16px 16px`.
- `void Deconstruct(out GradientKind Kind, out ColorF From, out ColorF To, out float Angle, out float Width)`
- `static GradientFill Linear(ColorF from, ColorF to, float angleDegrees = 180)`: From one colour to the other along the angle, in degrees as in CSS: 90 runs left to right.
- `static GradientFill Radial(ColorF inner, ColorF outer, bool toEdges = false)`: From the centre to the corners, or to the edges when `toEdges`.
- `static GradientFill Stripes(ColorF first, ColorF second, float width, float angleDegrees = 180)`: Bands `width` px wide in turn along the angle.
