# VectorPath

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Sealed class: A vector shape for `ui.Icon(...)`: outlines in a view box, filled (non-zero or even-odd) or stroked, drawn in the element's text colour. Parse SVG path data (`Parse`) or build one (`PathBuilder`). Immutable and registered by `VectorPath.Id` so the render thread can find it. `Parse` and `WithStroke` return the same object for the same arguments, so calling them in `Render` does not grow anything; paths are never released.

- `RectF Bounds { get; }`: The bounds of the points (control points included).
- `FillRule Fill { get; }`
- `int Id { get; }`: Unique, positive; what the compositor is sent.
- `ReadOnlySpan<IconLayer> Layers { get; }`: The layers of an icon made with `Layered`, drawn in turn, each over the one before; empty for a plain path, which is drawn in the element's text colour.
- `ReadOnlySpan<Vector2> Points { get; }`: One per Move and Line, three per Cubic, none per Close.
- `PathStroke Stroke { get; }`: A stroke width of 0: filled.
- `bool Themed { get; }`: Whether a layer takes its colour from the theme (`IconLayer.ThemeColor`).
- `ReadOnlySpan<PathVerb> Verbs { get; }`
- `RectF ViewBox { get; }`: The coordinate space of the points; the element draws it scaled to fit its box (aspect kept, centred).
- `static VectorPath Circle(float cx, float cy, float radius, float viewBoxSize = 24)`: A circle, as SVG `<circle cx cy r>`, in a square view box from (0, 0). The same arguments return the same path, so it can be called in `Render`.
- `static VectorPath? Find(int id)`: The registered path with this id, or null once it was let go of and collected.
- `VectorPath ForTheme(object theme)`: The icon with each themed layer in `theme`'s colour: itself if no layer is themed. Made once per theme and kept, so `ui.Icon` calls it each render; a theme change draws the new colours at once rather than fading them, as the icon is one bitmap.
- `static VectorPath Layered(RectF viewBox, params IconLayer[] layers)`: An icon of several paths in colours of their own, as an SVG of filled shapes is: a file's sheet, its folded corner and a coloured mark, or a folder's back and front in two shades with a gradient. `ui.Icon` draws it as one element, rasterized once per size into the colour atlas as emoji are; the element's text colour no longer tints it, but its opacity still fades it. Each layer's path is in the same square view box from (0, 0). Make it once and keep it, not in `Render`: each call makes a new path, rasterized anew. One let go of (a diagram's, edited) is collected once no element shows it.
- `static VectorPath Layered(float viewBoxSize, params IconLayer[] layers)`: An icon of several paths in colours of their own, as an SVG of filled shapes is: a file's sheet, its folded corner and a coloured mark, or a folder's back and front in two shades with a gradient. `ui.Icon` draws it as one element, rasterized once per size into the colour atlas as emoji are; the element's text colour no longer tints it, but its opacity still fades it. Each layer's path is in the same square view box from (0, 0). Make it once and keep it, not in `Render`: each call makes a new path, rasterized anew. One let go of (a diagram's, edited) is collected once no element shows it.
- `static VectorPath Parse(string data, RectF viewBox, FillRule fill = NonZero)`: Parses SVG path data (`d`): M L H V C S Q T A Z in absolute and relative forms, with repeated arguments and flags written without separators. Arcs become cubics. Throws `FormatException` on malformed data.
- `static VectorPath Parse(string data, float viewBoxSize = 24, FillRule fill = NonZero)`: Parses SVG path data in a square view box from (0, 0) (24 is common for icon sets).
- `static VectorPath ParseToFit(string data, FillRule fill = NonZero)`: Parses SVG path data drawn to fill its box whatever coordinates it was written in, as XAML draws a geometry in a `PathIcon` or a `Path` with `Stretch="Uniform"`: the view box is the square round the path's bounds (control points included), centred on them. For icon sets that mix scales, a 16-unit icon beside a 512-unit one, where `Parse` would need each one's size.
- `static VectorPath Rect(float x, float y, float width, float height, float radius = 0, float viewBoxSize = 24)`: A rectangle, its corners rounded by `radius`, as SVG `<rect x y width height rx>`, in a square view box from (0, 0). The same arguments return the same path, so it can be called in `Render`.
- `VectorPath WithStroke(float width, LineCap cap = Butt, LineJoin join = Miter, float miterLimit = 4)`: The path with this stroke instead of a fill (the same object each time for the same stroke).
