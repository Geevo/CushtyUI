# TextRun

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Readonly struct: One style run of a paragraph: characters up to `TextRun.End` (UTF-16, exclusive) are shaped with this font and size. Runs are given in order and the last one ends at the text's length. `TextRun.PadStart` and `TextRun.PadEnd` are space before the run's first character and after its last, as CSS pads an inline box: the room a filled span (inline code) gets round its text. `TextRun.Rise` lifts the run's glyphs off the line's baseline, in logical px (lowers them when negative), as a superscript or subscript sits: the line makes room for it.

- `TextRun(int End, FontId Font, float Size, float PadStart = 0, float PadEnd = 0, float Rise = 0)`: One style run of a paragraph: characters up to `TextRun.End` (UTF-16, exclusive) are shaped with this font and size. Runs are given in order and the last one ends at the text's length. `TextRun.PadStart` and `TextRun.PadEnd` are space before the run's first character and after its last, as CSS pads an inline box: the room a filled span (inline code) gets round its text. `TextRun.Rise` lifts the run's glyphs off the line's baseline, in logical px (lowers them when negative), as a superscript or subscript sits: the line makes room for it.
- `int End { get; init; }`
- `FontId Font { get; init; }`
- `float PadEnd { get; init; }`
- `float PadStart { get; init; }`
- `float Rise { get; init; }`
- `float Size { get; init; }`
- `void Deconstruct(out int End, out FontId Font, out float Size, out float PadStart, out float PadEnd, out float Rise)`
