# Outline

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: A border: its width on each side and its colour, `border: (1, theme.Border)` all round or `border: (new Edges(0, 0, 1, 0), theme.Border)` on the right only.

- `Outline(Edges Widths, ColorF Color)`: A border: its width on each side and its colour, `border: (1, theme.Border)` all round or `border: (new Edges(0, 0, 1, 0), theme.Border)` on the right only.
- `ColorF Color { get; init; }`
- `Edges Widths { get; init; }`
- `void Deconstruct(out Edges Widths, out ColorF Color)`
