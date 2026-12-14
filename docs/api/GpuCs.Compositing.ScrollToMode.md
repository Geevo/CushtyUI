# ScrollToMode

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Compositing](GpuCs.Compositing.md). Enum.

- `Animate`: Animate there with the scroll spring (Home, End).
- `AnimateBy`: Animate by (x, y) from the current target (PageUp/PageDown, arrow keys).
- `Hold`: Stop where it is drawn now, both axes, the amounts unused (a touch on a fling).
- `Snap`: Jump there (direct manipulation: scrollbar dragging).
