# TerminalStyle

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Readonly struct: A cell's colours and attributes.

- `TerminalStyle(TerminalColor Foreground, TerminalColor Background, TerminalAttributes Attributes)`: A cell's colours and attributes.
- `TerminalAttributes Attributes { get; init; }`
- `TerminalColor Background { get; init; }`
- `TerminalColor Foreground { get; init; }`
- `bool IsPlain { get; }`: Drawn as a blank on the terminal's background: nothing to keep at a line's end.
- `void Deconstruct(out TerminalColor Foreground, out TerminalColor Background, out TerminalAttributes Attributes)`
