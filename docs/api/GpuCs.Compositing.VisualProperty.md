# VisualProperty

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Compositing](GpuCs.Compositing.md). Enum: Animatable property groups of a visual. Each maps to 1–4 scalar spring channels.

- `BorderColor`: r, g, b, a.
- `BorderLine`: The border's line in x (`BorderLine`). Set at once.
- `BorderSides`: Border sides: each side's share of the border width (top, right, bottom, left; all 0 = every side whole), and the line in `Vector4` order after them is sent as `VisualProperty.BorderLine`. Set at once.
- `BorderWidth`: Border width in x.
- `Bounds`: x, y, width, height (logical px).
- `BoundsTrail`: Trailing bounds x, y, width, height (logical px), usually on a slower spring than `VisualProperty.Bounds`. The visual is drawn over both rects, so the edge that leads moves on the bounds' spring and the one that trails on this one's: it stretches as it moves and catches up.
- `CornerRadius`: Uniform corner radius in x.
- `Fill`: r, g, b, a.
- `Glass`: Glass lens: blur, depth, lens width (logical px), chroma split. Set at once; the tint is the fill.
- `GlassLook`: Glass: saturation x, minimum contrast y, z = 1 drawn as glass (0 not), magnification w.
- `GlassRim`: Glass: r, g, b of the rim light, its strength in a.
- `GlassSurface`: Glass: haze in x, texture strength in y, texture scale in z, grain in w.
- `GlassText`: Glass: r, g, b, a of the text on it (for the contrast minimum).
- `Gradient`: Gradient: angle in radians in x (animated); kind in y (`GradientKind`, set at once).
- `GradientColor`: The gradient's end colour r, g, b, a; the fill is its start.
- `Liquid`: Liquid: x > 0 makes the visual a liquid group with that blend distance (logical px); y is the group a member belongs to (its visual id, as the float's bits; 0 = none). Set at once. A group draws its members' boxes as one shape (`QuadPrimitive.KindLiquid`), as glass when the group is glass.
- `Opacity`: Opacity in x.
- `PinnedGlyphs`: A text field's line numbers: x glyphs at the end of its run go down with its scroll but not across, and what does scroll across (its text, caret and marks) is clipped short of y logical px from its left, the gutter they stay in. x = 0: none. Set at once.
- `Reveal`: x = 1: the visual and what it holds are clipped to its bounds while they spring, so an element growing into its place from no height is uncovered as what follows it makes room, not drawn under it. Dropped once they settle. Set at once.
- `Rotation`: Drawn rotation in x (degrees, clockwise, animated); transform origin in y, z (fractions of the size, set at once).
- `ScrollGutter`: The strip a scroll container keeps for its bars, right in x and bottom in y (logical px): its content is clipped short of it. Set at once.
- `ScrollOffset`: Scroll offset x, y of a scroll container (logical px).
- `ScrollbarHover`: A scroll container's bar with the pointer over it: x = 1 over it and 0 not (animated), y the thickness its thumb grows to (logical px; 0 or less keeps its own). The thumb's colour moves to `ChromeColor.ScrollbarHover` with it.
- `Shadow`: Drop shadow geometry: offset x, offset y, blur radius, spread (logical px).
- `ShadowColor`: Drop shadow r, g, b, a (alpha 0 = none).
- `TextColor`: r, g, b, a of the visual's glyph run.
- `Transform`: Drawn transform: translate x, y (logical px), scale x, y. With any transform the visual places what is under it.
