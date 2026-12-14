# LoopKind

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Compositing](GpuCs.Compositing.md). Enum.

- `Bounce`
- `None`
- `Shimmer`: A light through a text's glyphs, left to right once a period: the glyphs under it at the text's colour, the rest faded to `from` of it (0.45 when 0), for "Working…" or "Thinking". It doesn't move the text.
- `Slide`
- `Spin`
- `Sweep`: Across the window from its left edge to its right at a steady pace, then a rest of the period's length; at the same place on every visual sweeping at once, so a skeleton's blocks shimmer as one.
