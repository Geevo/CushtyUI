# ElementFlags

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Enum: What an element is, for an inspector: set from what it was described with and how it was laid out.

- `AlphaGroup`
- `Animated`
- `Clickable`
- `Clips`
- `Disabled`
- `Draggable`
- `Ellipsis`: Text that ends in "…" where it doesn't fit, so it may be wider than its box.
- `Focused`
- `Hovered`
- `Icon`: An icon (`ui.Icon`): a path drawn in the text colour.
- `Inert`
- `Modal`: A dialog: while it's open, what's outside it takes no clicks.
- `NoHit`: The pointer goes through it to what's under (`HitTest(false)`, or a box round it).
- `None`
- `Popup`
- `Scrolls`
- `ShowOnHover`
- `StickToEnd`
- `Text`
- `TransformGroup`
- `Virtual`
