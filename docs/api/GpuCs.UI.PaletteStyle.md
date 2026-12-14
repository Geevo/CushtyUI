# PaletteStyle

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: A `CommandPalette`'s look where an app's differs from gpu-cs's: each left unset is the default. A palette's keys follow `Theme.KeyCaps`.

- `ColorF? FieldFill { get; init; }`: The search row's fill; null is the theme's field, transparent none.
- `float FieldHeight { get; init; }`: The search row's height; 0 is 40.
- `ColorF? FieldRule { get; init; }`: A 1 px line under the search row; null is none.
- `bool GroupBesideName { get; init; }`: The group drawn faint right after the name rather than at the row's end.
- `ColorF? LitFill { get; init; }`: The fill of the row Enter takes; null is the theme's selection.
- `float RowHeight { get; init; }`: A row's height; 0 is 34.
- `float Top { get; init; }`: How far below the window's top it opens; 0 is 72.
- `float Width { get; init; }`: Its width in logical px; 0 is 600.
