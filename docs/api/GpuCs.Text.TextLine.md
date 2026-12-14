# TextLine

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Struct.

- `float Baseline`: Baseline in layout coordinates (glyphs' `LayoutGlyph.Y` is relative to the layout too).
- `int CharEnd`: Character index where the line starts, and where a caret at its end goes (before a wrapping space or the line break).
- `int CharStart`: Character index where the line starts, and where a caret at its end goes (before a wrapping space or the line break).
- `int Count`
- `float Height`: Top edge and height in layout coordinates. With a natural line height each line fits the fonts it uses (a line with CJK or Thai from a taller fallback font is taller than a Latin one); with an explicit `TextStyle.LineHeight` every line has that height.
- `bool Rtl`: The line's paragraph runs right to left: Start alignment means the right edge.
- `int Start`: Glyph range.
- `float Top`: Top edge and height in layout coordinates. With a natural line height each line fits the fonts it uses (a line with CJK or Thai from a taller fallback font is taller than a Latin one); with an explicit `TextStyle.LineHeight` every line has that height.
- `float Width`
