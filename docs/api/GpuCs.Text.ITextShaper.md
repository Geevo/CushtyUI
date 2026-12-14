# ITextShaper

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Interface: Turns text into positioned glyphs (application thread). Implementations keep their own scratch buffers so shaping allocates nothing once warmed up.

- `bool LastParagraphRtl { get; }`: Whether the paragraph last passed to `Shape` runs right to left (its first strong character is right-to-left).
- `DecorationMetrics GetDecorationMetrics(FontId font, float size)`: Underline and strikethrough metrics of `font` at `size`.
- `FontMetrics GetMetrics(FontId font, float size)`
- `void LineBreaks(ReadOnlySpan<char> text, Span<byte> breaks)`: Fills `breaks` (one entry per UTF-16 unit of `text`) with the `LineBreak` class of the position after it. The default allows breaks after spaces only.
- `bool RefreshFonts()`: Looks again for fonts for the characters it had none for, if the system's fonts changed since: true when they did (text is then laid out again). The host asks as a window is activated and as it comes to rest.
- `int Shape(ReadOnlySpan<char> text, FontId font, float size, ref ShapedGlyph[] glyphs)`: Shapes `text` as one line. Grows `glyphs` if needed and returns the glyph count. Pen positions start at 0.
- `int Shape(ReadOnlySpan<char> text, ReadOnlySpan<TextRun> runs, TextDirection direction, ref ShapedGlyph[] glyphs)`: Shapes as `Shape`, the paragraph running `direction` rather than its first strong character's way. The default ignores it.
- `int Shape(ReadOnlySpan<char> text, ReadOnlySpan<TextRun> runs, ref ShapedGlyph[] glyphs)`: Shapes `text` as one line made of style runs (`runs` cover the text in order). Bidi levels are worked out over the whole text, so right-to-left text reorders across runs. A glyph's packed font (see `GlyphIds`) is relative to its own run's font. The default shapes each run on its own and lays them end to end (no bidi across runs).
