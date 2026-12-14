# PaletteWords

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: What a `CommandPalette` calls what it lists, where it lists something other than commands (files, a document's headings): each left unset is the default.

- `string? Name { get; init; }`: The dialog's and its list's name, read by a screen reader; null is "Commands".
- `string? NoMatches { get; init; }`: Shown when nothing matches what's typed; null is "No commands match".
- `string? Recent { get; init; }`: Beside one taken lately, listed first while nothing is typed; null is "recently used".
- `string? Search { get; init; }`: The search field's name, read by a screen reader; null is "Search commands".
