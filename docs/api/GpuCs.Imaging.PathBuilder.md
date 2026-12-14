# PathBuilder

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Sealed class: Builds a `VectorPath` from moves, lines, curves and arcs.

- `PathBuilder()`
- `Vector2 Current { get; }`
- `PathBuilder ArcTo(float rx, float ry, float rotationDegrees, bool largeArc, bool sweep, float x, float y)`: An SVG elliptical arc to (x, y) (the `A` command), as up to four cubics.
- `VectorPath Build(RectF viewBox, FillRule fill = NonZero, PathStroke stroke = default(PathStroke))`: A registered path in this view box.
- `VectorPath Build(float viewBoxSize = 24, FillRule fill = NonZero, PathStroke stroke = default(PathStroke))`
- `PathBuilder Circle(float cx, float cy, float radius)`: A circle (two arcs), as SVG `<circle>`.
- `PathBuilder Close()`
- `PathBuilder CubicTo(float x1, float y1, float x2, float y2, float x, float y)`
- `PathBuilder LineTo(float x, float y)`
- `PathBuilder MoveTo(float x, float y)`
- `PathBuilder Path(string data)`: Adds SVG path data (`d`), as `Parse` reads it, to what is built so far: a glyph that is a circle or a rounded rectangle and a few strokes, `new PathBuilder().Circle(11, 11, 7).Path("M16 16l5 5")`. Throws `FormatException` on malformed data.
- `PathBuilder QuadTo(float x1, float y1, float x, float y)`: A quadratic Bézier (stored as the equal cubic).
- `PathBuilder Rect(float x, float y, float width, float height, float radius = 0)`: A rectangle, optionally rounded, as SVG `<rect>`.
