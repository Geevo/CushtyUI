# TerminalColors

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Record: A terminal's colours: its background and text, the cursor, and the 16 colours programs name (black, red, green, yellow, blue, magenta, cyan and white, then their bright forms). The other 240 of the 256 are xterm's.

- `TerminalColors(ColorF Background, ColorF Foreground, ColorF Cursor, ColorF[] Palette)`: A terminal's colours: its background and text, the cursor, and the 16 colours programs name (black, red, green, yellow, blue, magenta, cyan and white, then their bright forms). The other 240 of the 256 are xterm's.
- `ColorF Background { get; init; }`
- `ColorF Cursor { get; init; }`
- `ColorF Foreground { get; init; }`
- `ColorF[] Palette { get; init; }`
- `void Deconstruct(out ColorF Background, out ColorF Foreground, out ColorF Cursor, out ColorF[] Palette)`
- `static TerminalColors For(Theme theme)`: VS Code's terminal colours, on the theme's background in its text colour. The same theme gives back the same colours, so asking each render allocates nothing.
- `ColorF Of(TerminalColor color, ColorF fallback)`: The colour a cell carries, or `fallback` when it has none.
