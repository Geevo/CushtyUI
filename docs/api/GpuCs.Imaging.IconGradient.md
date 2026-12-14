# IconGradient

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Readonly struct: A linear gradient across an icon layer, as SVG's `<linearGradient>`: `IconGradient.From` where it is `IconGradient.Start`, `IconGradient.To` where it is `IconGradient.End`, and the colours held beyond them. The points are in the view box's coordinates, as SVG's `gradientUnits="userSpaceOnUse"`, or with `IconGradient.InShapeBounds` fractions of the layer's bounds from (0, 0) at its top left to (1, 1) at its bottom right, as SVG's default `objectBoundingBox`, so a diagonal is skewed with a box that isn't square.

- `IconGradient(Vector2 From, Vector2 To, ColorF Start, ColorF End, bool InShapeBounds = false)`: A linear gradient across an icon layer, as SVG's `<linearGradient>`: `IconGradient.From` where it is `IconGradient.Start`, `IconGradient.To` where it is `IconGradient.End`, and the colours held beyond them. The points are in the view box's coordinates, as SVG's `gradientUnits="userSpaceOnUse"`, or with `IconGradient.InShapeBounds` fractions of the layer's bounds from (0, 0) at its top left to (1, 1) at its bottom right, as SVG's default `objectBoundingBox`, so a diagonal is skewed with a box that isn't square.
- `ColorF End { get; init; }`
- `Vector2 From { get; init; }`
- `bool InShapeBounds { get; init; }`
- `ColorF Start { get; init; }`
- `Vector2 To { get; init; }`
- `static IconGradient Across(ColorF start, ColorF end)`: From left to right of the layer's shape, in bounding-box units.
- `void Deconstruct(out Vector2 From, out Vector2 To, out ColorF Start, out ColorF End, out bool InShapeBounds)`
- `static IconGradient Down(ColorF start, ColorF end)`: From top to bottom of the layer's shape, as SVG's `x1="0" y1="0" x2="0" y2="1"` in bounding-box units.
