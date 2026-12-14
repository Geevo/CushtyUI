# CommandKind

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Compositing](GpuCs.Compositing.md). Enum.

- `BoundsFollow`: What the visual is in moves on a spring and the visual keeps its place in it: its position goes on that spring, Value = (the visual it's in, dx, dy from that one's corner), after its bounds are set.
- `BoundsShift`: What the visual is in jumped (moved at once, not on a spring): moves the visual by Value = (dx, dy) at once, keeping any move of its own in progress, so it goes with what it's in.
- `BoxRect`: A piece of the visual's box (a span's part of one line): with any of these the visual's fill and border are drawn in each piece instead of its bounds, and it is hit only inside them.
- `ClearDecorations`: Clears the visual's text decorations (one visual has them at a time: the focused field).
- `CreateVisual`
- `Highlight`: A selection highlight behind the visual's text: Value = (x, y, w, h) relative to the visual.
- `InactiveSelectRect`: A selection behind the visual's text while it hasn't the focus (a field whose find box has it), in the selection's colour at half its strength.
- `LineRect`: A line drawn over the visual's text in its text colour (underline, strikethrough).
- `MatchRect`: A find match highlighted behind the visual's text, in `ChromeColor.Match`; two over each other for the current one.
- `PlotPoint`: One point of a plot, in order: Value = (x, y, 0, 0), 0 to 1 across and up the visual. NaN y: a gap.
- `PlotStyle`: Starts a plot's points in the visual's rectangles (after `CommandKind.SetRects`): Value = (line width in logical px, the area's opacity under the line, 0, 0). The line is drawn in the text colour.
- `RemoveVisual`
- `RetireVisual`: Closes a popup with a fade: the visual and every visual clipped under it leave the id space at once (the ids can be reused straight away) and keep painting until the fade settles, then are removed.
- `ScrollBy`: Wheel/trackpad input: Value = (dx, dy) in logical px. Applied with rubber-banding on the render thread.
- `ScrollIntoView`: Scrolls the container just enough to show Value (x, y, w, h, relative to its content).
- `ScrollIntoViewCentred`: As `CommandKind.ScrollIntoView`, but an area out of view is scrolled to the middle of the view rather than to its nearer edge (a row type-ahead lands on); one already in view stays where it is.
- `ScrollShift`: Content moved inside a scroll container (rows loaded above, a row above the view resized): moves the offset by Value = (dx, dy) at once, keeping any scroll in progress, so what is in view stays where it is.
- `ScrollTo`: Scrolls to a position: Value = (x, y, `ScrollToMode`, 1 while a scrollbar is being dragged). NaN leaves that axis alone; the result is clamped to the content (never overscrolls).
- `SelectRect`: A selection highlight drawn behind the visual's text.
- `SetBackground`
- `SetCaret`: The text caret: Value = (x, top, height) relative to the visual; height 0 hides it. There is one caret: setting it on another visual moves it. It blinks on the render thread, restarting at `CompositorCommand.Time`.
- `SetChromeColor`: One of the window's own colours (`ChromeColor` in VisualId): Value = r, g, b, a.
- `SetClip`: Value.X = visual id of the nearest clipping/scrolling ancestor (0 = none). Bounds are relative to its content.
- `SetImage`: Draws an image in the visual: Value = (`ImageSource.Id`, `ImageFit`, a version that changes when the image finishes loading). Id 0 removes it. It paints above the fill, below text.
- `SetLoop`: A looping motion on the visual, sampled from the clock on the render thread: `LoopKind` in Value.X, the period in seconds in Value.Y; a slide moves from Value.Z to Value.Z + Value.W of the visual's own width; a bounce lifts it by Value.W of its own height, Value.Z of a period late. Drawn frames continue only while a looping visual is drawn. Kind None stops it.
- `SetOrder`: Sets the paint order key (Value.X); lower paints first. Visuals default to creation order.
- `SetPath`: Draws a vector path in the visual's text colour: Value.X = `VectorPath.Id` (0 removes it). Its view box is fitted into the visual (aspect kept, centred). It paints above the fill and any image.
- `SetProperty`
- `SetRects`: Replaces the visual's text rectangles: Value.X = count, followed by that many `CommandKind.BoxRect`, `CommandKind.LineRect` and `CommandKind.SelectRect`. Each is Value = (x, y, w, h) relative to the visual.
- `SetScrollExtent`: Makes the visual a scroll container: Value = (content width, content height, scrollbar thickness; 0 = no bars, 1 to stay at the end: scrolled to the bottom when the content grows, it scrolls on to the new bottom).
- `SetScrollFollow`: The visual and the sideways scroll of the scroller with visual id Value.X (0 stops it), as `ScrollFollowMode` Value.Y says: its children follow it (a table's header moving with its body), it stays put (a pinned column), or it is clipped to between x Value.Z and Value.W as laid out, the edges of the columns pinned at the start and at the end.
- `SetScrollRange`: A scroll container showing part of a longer document (a list of millions of rows laid out from an origin near the view): Value = (where its content starts in the document, the document's height; 0 for none), so its scrollbar is the whole document's.
- `SetText`: Starts a new glyph run: Value = (glyph count, font id, font size, 1 = clip the run to the visual's own bounds). Followed by that many `CommandKind.TextGlyph`.
- `SetViewport`
- `SetWindowActive`: Whether the window has focus (Value.X 1 or 0), for the shadow of a frame of its own.
- `SetWindowHidden`: The window is hidden or minimised (Value.X = 1) or shown again (0): looping motion draws no frames while hidden.
- `SpellRect`: A wavy line under a misspelled word, over the visual's text: Value = (x, y, w, h), the line's box.
- `TextGlyph`: One glyph of the current run: Value = (glyph id, x, baseline y) relative to the visual's origin.
- `Trim`: The app is at rest: what grew for a busier moment (visuals, their springs, glyph runs) shrinks to what is shown now, and the renderer's buffers with it. Nothing on screen changes.
- `Underline`: An underline over the visual's text (IME composition): Value = (x, y, w, h) relative to the visual.
