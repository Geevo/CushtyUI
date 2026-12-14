# TerminalColor

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Readonly struct: A colour as a terminal program names it: the terminal's own (foreground or background), one of the 256 of its palette, or red, green and blue.

- `TerminalColor(uint Value)`: A colour as a terminal program names it: the terminal's own (foreground or background), one of the 256 of its palette, or red, green and blue.
- `static TerminalColor Default { get; }`
- `int Index { get; }`: The palette index, or the 0xRRGGBB value.
- `bool IsDefault { get; }`
- `bool IsPalette { get; }`
- `bool IsRgb { get; }`
- `uint Value { get; init; }`
- `void Deconstruct(out uint Value)`
- `static TerminalColor Palette(int index)`
- `static TerminalColor Rgb(int red, int green, int blue)`
