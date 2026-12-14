# TextMatch

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: A stretch of a text field's text that a search found, highlighted behind it in the theme's match colour. `TextMatches` gives a field its matches.

- `TextMatch(int Start, int Length)`: A stretch of a text field's text that a search found, highlighted behind it in the theme's match colour. `TextMatches` gives a field its matches.
- `int Length { get; init; }`
- `int Start { get; init; }`
- `void Deconstruct(out int Start, out int Length)`
