# QuadPrimitive

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Scene](GpuCs.Scene.md). Struct: A rounded, optionally bordered rectangle. This exact layout is uploaded to the GPU as an instance, so it is kept blittable and 16-byte aligned (128 bytes). Coordinates are logical pixels; the renderer applies the DPI scale.

- `Vector4 Background`
- `Vector4 BorderColor`
- `float BorderWidth`
- `Vector4 Bounds`
- `Vector4 Clip`
- `Vector4 ClipRadii`: Rounds `QuadPrimitive.Clip`'s corners (top-left, top-right, bottom-right, bottom-left; logical px): what is drawn is cut to the rounded rect, as a rounded box with overflow hidden cuts its children. Zero: square.
- `Vector4 CornerRadii`
- `float Glass`: Glass quads: index into `Scene.Glasses`. Liquid quads: the same, or -1 when not glass.
- `float GlyphScale`: Glyphs only. 0: the atlas image is drawn 1:1 at a whole-pixel origin. Otherwise the image was rasterized at a nearby size and is resampled to the quad's bounds (text whose size is animating).
- `readonly bool IsGlass { get; }`: Drawn as glass: a glass quad, or a liquid group of glass.
- `float Kind`: `QuadPrimitive.KindRect`, `QuadPrimitive.KindGlyph` (an 8-bit atlas coverage mask) or `QuadPrimitive.KindColorGlyph` (a premultiplied colour atlas image).
- `static float KindArc = 10`: An arc with round ends: `QuadPrimitive.BorderWidth` wide along the inside of the edge of the largest square centred in `QuadPrimitive.Bounds`, clockwise from `QuadPrimitive.CornerRadii`.X radians past 12 o'clock through `QuadPrimitive.CornerRadii`.Y radians (2 pi or more: a whole ring). Its colour goes from `QuadPrimitive.Background` at the start to `QuadPrimitive.BorderColor` at the end.
- `static float KindColorGlyph = 2`
- `static float KindGlass = 6`: Glass: a rounded rect that shows the scene drawn before it, blurred, bent near its edge and tinted by `QuadPrimitive.Background`, with a rim light; `QuadPrimitive.Glass` indexes its look in `Scene.Glasses`. A border is drawn over it as on a rect.
- `static float KindGlyph = 1`
- `static float KindGradient = 5`: A gradient-filled rounded rect: `QuadPrimitive.Background` to `QuadPrimitive.BorderColor` (straight RGBA), `QuadPrimitive.BorderWidth` the angle in radians (0 = to top, clockwise, as in CSS), `QuadPrimitive.GlyphScale` 0 for linear, 1 for radial (from the centre to the farthest corner), 2 for radial to the edges, or 2 plus a band width (logical px) for stripes, the two colours in turn along the angle from the rect's start. No border: one is drawn over it.
- `static float KindImage = 3`: A premultiplied RGBA image from the image atlas: `QuadPrimitive.BorderColor` is the source rect in atlas texels (x, y, w, h; fractional when cropped), stretched over `QuadPrimitive.Bounds` with bilinear filtering, rounded by `QuadPrimitive.CornerRadii`, faded by `QuadPrimitive.Background`.W and `QuadPrimitive.Opacity`.
- `static float KindLayer = 9`: A layer: what the quads of `Scene.Layers`' range drew into a texture of their own, drawn at `QuadPrimitive.Opacity` over `QuadPrimitive.Bounds` (window coordinates, no transform), as CSS composites an element with opacity: once, as a group, so its parts don't show through each other.
- `static float KindLiquid = 7`: A liquid group: up to 8 rounded rects (`QuadPrimitive.LiquidStart`, `QuadPrimitive.LiquidCount`) drawn as one shape, their distance functions joined with a smooth minimum over `QuadPrimitive.CornerRadii`.X (logical px), so shapes closer than that grow a neck and merge. Filled with the shapes' fills blended by nearness, or drawn as glass when `QuadPrimitive.Glass` is 0 or more. `QuadPrimitive.Bounds` covers them all.
- `static float KindPlot = 8`: One segment of a plotted line, with the area under it: `QuadPrimitive.CornerRadii` = its ends (ax, ay, bx, by; logical px, ax <= bx), `QuadPrimitive.BorderWidth` the line's width and `QuadPrimitive.Background` its colour, drawn with round ends. Under it, from ax up to bx, `QuadPrimitive.BorderColor` fills down to the baseline y in `QuadPrimitive.Glass`, fading to nothing there from its full alpha at the y in `QuadPrimitive.GlyphScale` (the plot's top).
- `static float KindRect = 0`: A rounded rect with a uniform solid border of `QuadPrimitive.BorderWidth`. With `QuadPrimitive.GlyphScale` 1 (solid), 2 (dashed) or 3 (dotted), the border has a width per side instead: `QuadPrimitive.BorderWidth` the top, `QuadPrimitive.Glass` the right, `QuadPrimitive.LiquidStart` the bottom and `QuadPrimitive.LiquidCount` the left.
- `static float KindShadow = 4`: A blurred rounded-rect shadow: `QuadPrimitive.Bounds` and `QuadPrimitive.CornerRadii` are the casting shape (offset and spread applied), `QuadPrimitive.Background` its colour, `QuadPrimitive.BorderWidth` the Gaussian sigma (logical px), and `QuadPrimitive.BorderColor` = (offset x, offset y, spread, 0) so the element's own box can be cut out of it.
- `float LiquidCount`: Liquid quads: the group's first shape in `Scene.LiquidShapes`, and how many (up to 8).
- `float LiquidStart`: Liquid quads: the group's first shape in `Scene.LiquidShapes`, and how many (up to 8).
- `float Opacity`
- `static int SizeInBytes = 128`
- `float Transform`: Index into `Scene.Transforms` (0 = none). With a transform, `QuadPrimitive.Bounds` and `QuadPrimitive.Clip` are in the transform's own (untransformed) space, and the transform's screen clip applies as well.
