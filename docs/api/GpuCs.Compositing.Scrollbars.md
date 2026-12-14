# Scrollbars

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Compositing](GpuCs.Compositing.md). Static class: Overlay scrollbar geometry, shared by the compositor (which draws the thumb every frame from the presented scroll offset) and the element tree (which hit-tests and drags it on the app thread). A bar exists only on an axis whose content overflows. Axis 0 = horizontal, 1 = vertical.

- `float Inset = 2`: Gap between the bar and the container's edges.
- `float MinThumb = 24`: Shortest thumb, so a 100,000-row list still has something to grab.
- `double OffsetForThumb(RectF rect, Vector2 extent, float thickness, int axis, float thumbStart)`: Inverse of `Thumb`: the scroll offset that puts the thumb's leading edge at `thumbStart`.
- `bool Thumb(RectF rect, Vector2 extent, float thickness, int axis, double offset, out RectF thumb)`: The thumb for scroll `offset` (overscroll is clamped: the thumb stays in its track).
- `bool Track(RectF rect, Vector2 extent, float thickness, int axis, out RectF track)`: The bar's track along `axis` inside the container's presented `rect`; false if that axis doesn't overflow.
