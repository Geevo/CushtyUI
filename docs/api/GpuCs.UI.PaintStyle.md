# PaintStyle

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Struct: Paint-only properties. A change here never causes layout.

- `ColorF BorderColor`
- `BorderLine BorderLine`
- `Vector4 BorderSides`: Each side's share of `PaintStyle.BorderWidth`: top, right, bottom, left, from 0 to 1. All zero (the default) draws every side at the full width. Set by `Border(Edges, ColorF)`.
- `float BorderWidth`
- `ColorF DragOverBorderColor`: The border's colour while a drag is over this drop target, and its width unless negative.
- `Vector4 DragOverBorderSides`: Each side's share of `PaintStyle.DragOverBorderWidth` when `PaintStyle.HasDragOverBorderSides`.
- `float DragOverBorderWidth`
- `ColorF DragOverFill`: The fill while a drag inside the app is over this drop target.
- `FeedbackMotion Feedback`: How hover and press feedback moves on this element; `PaintStyle.FeedbackSpring` with `FeedbackMotion.Spring`.
- `SpringSpec FeedbackSpring`
- `ColorF Fill`
- `GlassStyle Glass`
- `ColorF GlassText`
- `GradientKind Gradient`: With a gradient, `PaintStyle.Fill` is its start colour and `PaintStyle.GradientTo` its end.
- `float GradientAngle`: Linear gradients: degrees, 0 = towards the top, clockwise (CSS); 180 runs top to bottom.
- `ColorF GradientTo`
- `bool HasDragOverBorder`
- `bool HasDragOverBorderSides`
- `bool HasDragOverFill`
- `bool HasHoverBorder`
- `bool HasHoverBorderSides`
- `bool HasHoverFill`
- `readonly bool HasHoverPaint { get; }`: Whether anything about it changes while hovered: it lights up as a button does.
- `bool HasHoverTextColor`
- `bool HasPressedFill`
- `readonly bool HasPressedPaint { get; }`: Whether anything about it changes while pressed.
- `bool HasPressedTextColor`
- `bool HideOnHover`: The other way round from `PaintStyle.ShowOnHover`: hidden while that row is hovered or holds the focus, so a row's time can give way to its actions in the same place. Set by `HideOnHover`.
- `ColorF HoverBorderColor`: The border's colour while hovered, and its width when `PaintStyle.HoverBorderWidth` isn't negative.
- `Vector4 HoverBorderSides`: Each side's share of `PaintStyle.HoverBorderWidth`, as `PaintStyle.BorderSides`, when `PaintStyle.HasHoverBorderSides`: an `Outline` with a width of its own on each side.
- `float HoverBorderWidth`
- `ColorF HoverFill`
- `ColorF HoverTextColor`: The text's colour while hovered, or while the owner is with `PaintStyle.SharesHover`.
- `bool IsGlass`: Drawn as glass (`PaintStyle.Glass`, tinted by `PaintStyle.Fill`), its contrast kept against `PaintStyle.GlassText`.
- `float LiquidBlend`: A liquid group's blend distance (see `Element.Liquid`); 0 = not a group.
- `long Morph`: Morph key (see `Element.Morph`); 0 = none.
- `float Opacity`
- `ColorF PressedFill`
- `ColorF PressedTextColor`: The text's colour while pressed.
- `float Radius`
- `BoxShadow Shadow`
- `bool SharesHover`: Takes its hover and press from the nearest element above it that reacts to them: `PaintStyle.HoverFill` and `PaintStyle.PressedFill` show while that one is hovered or pressed. Set by `SharesHover`.
- `bool ShowOnHover`: Shown only while the pointer is over the nearest element above it that reacts to hover (a row with a hover fill or a click), or the focus is inside that element. Set by `ShowOnHover`.
- `float StripeWidth`: Stripes: how wide each band is, in logical px; a checker: how wide each square is.
- `ColorF TextColor`: Glyph colour of text elements.
- `Transform2D Transform`: Drawn transform (see `Transform2D`); identity by default.
