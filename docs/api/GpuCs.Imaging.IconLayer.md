# IconLayer

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Readonly struct: One layer of a layered icon (`Layered`): a path filled with a colour, `new IconLayer(sheet, paper)`, with a colour from the theme, `new IconLayer(sheet, ThemeColor: theme => theme.Field)`, or with a linear gradient across it, `new IconLayer(front, Gradient: ...)`; and cut to `IconLayer.Clip`'s shape if it has one, as SVG's `clip-path`.

- `IconLayer(VectorPath Path, ColorF Color = default(ColorF), IconGradient? Gradient = null, Func<object, ColorF>? ThemeColor = null, VectorPath? Clip = null)`: One layer of a layered icon (`Layered`): a path filled with a colour, `new IconLayer(sheet, paper)`, with a colour from the theme, `new IconLayer(sheet, ThemeColor: theme => theme.Field)`, or with a linear gradient across it, `new IconLayer(front, Gradient: ...)`; and cut to `IconLayer.Clip`'s shape if it has one, as SVG's `clip-path`.
- `VectorPath? Clip { get; init; }`: A shape in the icon's view box that the layer is cut to.
- `ColorF Color { get; init; }`: Its colour, unless it has a theme colour or a gradient.
- `IconGradient? Gradient { get; init; }`: A gradient across it in place of a colour.
- `VectorPath Path { get; init; }`: The layer's shape, in the icon's view box.
- `Func<object, ColorF>? ThemeColor { get; init; }`: Its colour in a theme: `ui.Icon` draws the icon in the window's theme.
- `void Deconstruct(out VectorPath Path, out ColorF Color, out IconGradient? Gradient, out Func<object, ColorF>? ThemeColor, out VectorPath? Clip)`
