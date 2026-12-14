# GlassStyle

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: The look of glass (`.Glass()`): what is behind the element shows through, blurred, saturated and tinted, bent near the edge as by a rounded lens, with a light along the rim. Lengths are logical px.

- `float Blur { get; init; }`: Gaussian blur of the backdrop (sigma).
- `float Chroma { get; init; }`: How far the colour channels split in the lens (0..1; 0: none).
- `float Depth { get; init; }`: How far in the edge reads what is behind it: the lens's strength (0: flat).
- `float Grain { get; init; }`: The strength of the fine static grain of a matt surface (0..1; 0.03 shows, 0.1 is rough).
- `float Haze { get; init; }`: How milky the glass is (0..1): the blurred backdrop is mixed towards the rim's colour by this much, flattening its contrast the way etched glass does, so what is behind is a soft wash of colour and not a picture.
- `float LensWidth { get; init; }`: The band along the edge that bends.
- `float Magnify { get; init; }`: How much the glass magnifies what is behind it, as a lens does (0..0.5; 0.1 reads a point a tenth of the way from the middle nearer it, so the picture grows by about a ninth). A liquid group has no one middle: none.
- `float MinContrast { get; init; }`: Minimum contrast ratio (WCAG) between the theme's text colour and the glass under it (0: none). Glass over a backdrop that would fall below it is darkened or lightened just enough.
- `ColorF Rim { get; init; }`: The rim light's colour; its alpha is its strength.
- `float Saturation { get; init; }`: Saturation of the backdrop (1: as is).
- `BoxShadow Shadow { get; init; }`: The shadow under glass that doesn't set its own.
- `float Texture { get; init; }`: How far a rough surface bends what is behind (logical px; 0: smooth). Fixed to the window, so a pebbled pane shows the same bumps wherever it moves over the picture. Use a small `GlassStyle.Blur` with it.
- `float TextureScale { get; init; }`: The distance between the bumps of `GlassStyle.Texture` (logical px).
- `ColorF Tint { get; init; }`: Laid over the blurred backdrop; its alpha is how much (the element's fill, so it animates and hovers).
- `GlassStyle Clear()`: Clear: a flat pane of window glass. No blur, half the tint, no magnifying and no colour split, and only a narrow bevel at the edge, so what is behind shows as it is and the pane is told by its rim and shadow.
- `GlassStyle Frosted()`: Frosted: etched glass. A heavy blur so what is behind is a soft wash of its own colours, kept vivid, with a little milky haze and a fine grain, no bend and no colour split, and only a thin bright line along the edge. Etched glass scatters light, so it is pale in either theme: its tint is the rim's light, thin, not a dark theme's dark veil, and the contrast minimum alone keeps light text readable on it.
