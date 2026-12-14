# PixelSnap

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs](GpuCs.md). Static class: Pixel snapping.

- `float Floor(float value)`: The whole pixel a glyph's pen falls in, as `Round` does: a pen a hair under a whole pixel counts as on it, or a letter stepped a pixel against the rest of its line in some frames of a drag.
- `float Round(float value)`: Rounds to the nearest whole number with halves going up. Unlike `Round` (halves to even), this commutes with integer shifts: an edge at 365.5 and one at 372.5 both round up, so a box moved by whole pixels keeps its snapped size. A half a hair under (float error: an icon half a pixel into a card at 1.25, the card at 1501 one frame and 1502 the next) rounds up too, or the icon stepped a pixel against the card in some frames of a drag and not others.
