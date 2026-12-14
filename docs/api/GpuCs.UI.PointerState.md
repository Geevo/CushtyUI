# PointerState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Class: The pointer moving over an element with `OnPointerMove` (at most once a frame), and leaving it.

- `PointerState()`
- `bool Inside { get; internal set; }`: False once, when the pointer has left the element.
- `Vector2 Point { get; internal set; }`: The pointer in the element's own space.
- `Vector2 Size { get; internal set; }`: The element's size as presented.
- `Vector2 WindowPoint { get; internal set; }`: The pointer in the window.
- `protected bool OnPointerMove()`: Runs before the message goes to `Update`; return false to send none.
