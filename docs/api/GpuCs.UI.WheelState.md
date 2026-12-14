# WheelState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Class: A mouse wheel or touchpad scroll over an element with `OnWheel`. Pass `accept` to take only matching wheel events (for example, `Ctrl+wheel` for zoom or horizontal deltas for pan) and let the rest bubble to the scroll container around the element.

- `WheelState(Func<WheelState, bool>? accept = null)`: A mouse wheel or touchpad scroll over an element with `OnWheel`. Pass `accept` to take only matching wheel events (for example, `Ctrl+wheel` for zoom or horizontal deltas for pan) and let the rest bubble to the scroll container around the element.
- `Vector2 Delta { get; internal set; }`: The scroll in logical px (positive: content moves up, as for a scroll container).
- `KeyModifiers Modifiers { get; internal set; }`
- `Vector2 Point { get; internal set; }`: The pointer in the element's own space.
- `protected bool OnWheel()`: Runs before the message goes to `Update`. Return false to leave the wheel to the scroll container around the element (no message is sent).
