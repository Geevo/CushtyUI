# LayoutStyle

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Struct: Layout-affecting properties. A change here marks the node (and its ancestors) for re-layout.

- `bool Absolute`: Taken out of flow and placed at `LayoutStyle.Offset` inside the parent's padding box.
- `Align AlignItems`
- `Align? AlignSelf`: This child's own cross-axis placement, over its parent's `LayoutStyle.AlignItems` (null: the parent's). Not stretched, an auto-sized child is as wide as its content but no wider than the parent, as CSS fits it.
- `bool Balance`: Wrapped lines evenly filled (as CSS's text-wrap: balance): as short as they can be in as few lines.
- `bool Clip`: Descendants are clipped to this element's bounds.
- `short Column`: In a grid: the cell's column and row, 1-based (0 = placed in the next free cell).
- `short ColumnSpan`: In a grid: columns and rows the cell spans (0 = 1).
- `Axis Direction`
- `float Gap`
- `bool Grid`: A grid: children are placed in cells of its column and row tracks instead of in a line.
- `float Grow`: Weight for taking remaining space along the parent's main axis (0 = don't grow).
- `bool GrowFromZero`: Grows from nothing rather than from its content's size, so growing siblings split the line by weight alone (`Share`).
- `Length Height`
- `Justify Justify`
- `bool KeepsSize`: Never gives way along the parent's main axis, as CSS's `flex-shrink: 0`: set by `shrink: false`, it keeps an ellipsised or wrapping text, or a growing child, at its size where it would shrink by default.
- `Edges Margin`: Room kept round the element in its row or column, as CSS's margin: the parent counts it in its size and places the element inside it, on top of `LayoutStyle.Gap`. Margins don't collapse into each other, and a grid, a wrapping row and a list's rows don't use them (a cell's padding or the gap does there).
- `float MaxHeight`: 0 = unbounded.
- `float MaxHeightOfParent`: The most of its parent's content height the element takes, as `LayoutStyle.MaxWidthOfParent`.
- `float MaxWidth`: 0 = unbounded.
- `float MaxWidthOfParent`: The most of its parent's content width the element takes, 0.55 for CSS's max-width: 55%; 0 = unbounded. With `LayoutStyle.MaxWidth` too, the smaller holds. It holds where a row or column places the element.
- `float MinHeight`
- `bool MinHeightGiven`: See `LayoutStyle.MinWidthGiven`.
- `float MinWidth`
- `bool MinWidthGiven`: A min width or height was given, which lets the element shrink to it along its row or column, as CSS's min-width: 0 lets a flex item shrink below its content.
- `bool NaturalWidth`: Kept at its content's width in a column that stretches its children, as a button is: at the column's start, unless it fills (`FillWidth`) or places itself (`AlignSelf`, `SelfStretch`).
- `Vector2 Offset`
- `Edges Padding`
- `Align PinX`: An absolute element's place in its parent before `LayoutStyle.Offset`: at the start (the default), the middle or the end of each axis. Set by `Pin`.
- `Align PinY`: An absolute element's place in its parent before `LayoutStyle.Offset`: at the start (the default), the middle or the end of each axis. Set by `Pin`.
- `short Row`: In a grid: the cell's column and row, 1-based (0 = placed in the next free cell).
- `float RowGap`: A grid's gap between rows (`LayoutStyle.Gap` is between columns).
- `short RowSpan`: In a grid: columns and rows the cell spans (0 = 1).
- `ScrollMode Scroll`: Scroll axes; content along them doesn't size the element. Implies `LayoutStyle.Clip`.
- `float Scrollbar`: Overlay scrollbar thickness on overflowing scroll axes (0 = none). Drawn and moved by the compositor.
- `bool ScrollbarGutter`: The content keeps out of the bar's way: a strip as wide as the bar, widened on hover, and the gap either side of it is added to the padding on the bar's side of each scroll axis, whether or not it overflows (as CSS's `scrollbar-gutter: stable`), so content doesn't move when a bar comes, and the content is clipped short of it. Set by `Scrollbars(gutter: true)`.
- `ScrollMode ScrollsItself`: The axes along which the app moves the content itself (a reader scrolling by line, its rows translated): the element clips, check treats its content as a scroller's, and nothing scrolls it natively, by wheel, keys or bar. Set by `ScrollsItself()`.
- `bool Shrink`: Gives way along the parent's main axis when the line is short of room, in proportion to its size and down to its min size, as CSS's flex-shrink does: a fixed `Width()` is then where it starts, not what it must be.
- `bool StickToEnd`: Scrolled to the bottom, a scroll container stays there as its content grows (a chat, a log).
- `Length Width`
- `bool Wrap`: Children that don't fit flow onto more lines (rows of a row, columns of a column), `LayoutStyle.RowGap` apart. It asks for the length of one line and shrinks like wrapping text.
