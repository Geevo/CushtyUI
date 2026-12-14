# TextLayout

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Sealed class: Shaped, line-broken text for one element (application thread). Owns reusable buffers, so re-laying out text of similar length allocates nothing. Shaping and line breaking are separate: a new wrap width (the element was arranged narrower or wider) only re-breaks the already shaped glyphs. Lines break where the shaper reports a break opportunity (UAX #14 with libunibreak: after spaces, between ideographs, after hyphens...), mid-word when a single word is too long, and at '\n'. Glyphs are kept in logical order until a line is emitted; each line is then reordered for display with the bidi algorithm's rule L2, and right-to-left paragraphs align to the right.

- `TextLayout()`
- `int GlyphCount { get; private set; }`
- `ReadOnlySpan<LayoutGlyph> Glyphs { get; }`
- `float Height { get; private set; }`
- `int LineCount { get; private set; }`
- `float LineHeight { get; private set; }`: Height of a line drawn only in the requested font (or the explicit line height). Lines that use a taller fallback font are taller: see `TextLine.Height`.
- `ReadOnlySpan<TextLine> Lines { get; }`
- `float MaxContentWidth { get; private set; }`: Widest paragraph without wrapping (the intrinsic, max-content width).
- `ReadOnlySpan<TextRun> Runs { get; }`: The style runs of the last layout (empty: the whole text in `TextLayout.Style`'s font and size).
- `TextStyle Style { get; private set; }`
- `ReadOnlySpan<char> Text { get; }`: The laid-out characters (a reused buffer: copy if you keep them).
- `float Width { get; private set; }`: Widest line at the current wrap width.
- `float WrapWidth { get; private set; }`
- `float AlignOffset(int line, float contentWidth)`: Horizontal offset `Place` gives `line` in a content box this wide: the alignment, mirrored for right-to-left paragraphs (Start is then the right edge, never pushed past the left edge).
- `float CaretX(int index, int line)`: Caret x for character `index` on `line` (see `LineOf`), before alignment (add `AlignOffset`). In right-to-left text the caret before a character is at that character's right edge.
- `static void FontsChanged()`: Fonts were added that may have characters laid out before without one (a font installed while the app runs): every layout shapes again the next time it's laid out, and `NeedsLayout` says so.
- `int HitTest(float x, float y)`: Character index nearest to (`x`, `y`): the caret position a click there gives.
- `int HitTestLine(int line, float x)`: Character index nearest to `x` on `line` (Up/Down keep the caret's x).
- `void KeepText(ReadOnlySpan<char> text)`: Records the text without shaping it (a tree with no shaper still reports its text).
- `void Layout(ITextShaper shaper, ReadOnlySpan<char> text, in TextStyle style, float wrapWidth)`: Shapes (if the text or style changed) and breaks lines. Allocates only to grow its buffers past their high-water mark.
- `void Layout(ITextShaper shaper, ReadOnlySpan<char> text, in TextStyle style, float wrapWidth, ReadOnlySpan<TextRun> runs)`: Lays out rich text: `runs` give each stretch of `text` its font and size (in order, the last ending at the text's length). The paragraph is shaped, bidi-ordered and broken as one text; a line's height and baseline fit every run on it. Empty runs: as `Layout`.
- `int LineAt(float y)`: The line at height `y` (layout coordinates), clamped to the first and last.
- `int LineOf(int index)`: The visual line holding a caret at character `index` (a caret at a wrap point goes to the later line).
- `bool NeedsLayout(ReadOnlySpan<char> text, in TextStyle style, float wrapWidth)`: True when the inputs differ from the last `Layout` (no allocation either way).
- `bool NeedsLayout(ReadOnlySpan<char> text, in TextStyle style, float wrapWidth, ReadOnlySpan<TextRun> runs)`: True when the inputs differ from the last `Layout` (no allocation either way).
- `int Place(ITextShaper shaper, float contentWidth, float contentHeight, ref LayoutGlyph[] output)`: Final placement in a content box of the given size: horizontal alignment, vertical centring and ellipsis truncation. Writes into `output` (grown if needed); returns the count.
- `int Place(ITextShaper shaper, float contentWidth, float contentHeight, ref LayoutGlyph[] output, ref int[]? lineEnds)`: `Place` that also writes, for each line, the end of its glyphs in `output` into `lineEnds` (grown if needed; not written when null).
- `float PlaceOffsetY(float contentHeight)`: Vertical offset `Place` applies in a content box this tall (text is centred unless `TextStyle.Top`).
- `bool Rebreak(float wrapWidth)`: Re-breaks the shaped text for a new wrap width without re-shaping. Returns true if the line breaks changed (glyph positions then changed too).
- `int RunOf(int index)`: The style run character `index` belongs to (0 without runs).
