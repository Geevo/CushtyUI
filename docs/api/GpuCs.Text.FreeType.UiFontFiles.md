# UiFontFiles

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text.FreeType](GpuCs.Text.FreeType.md). Record: The files of an app's own UI faces (`CreateDefault`): ids 0 to 4. The bold may be any heavier weight (a semibold, say): it is what `Bold()` draws.

- `UiFontFiles()`
- `string? Bold { get; init; }`
- `string? BoldItalic { get; init; }`
- `float BoldWeight { get; init; }`: The bold and bold italic faces' weight where they are a variable font; 0 is the font's own.
- `string? Italic { get; init; }`
- `string? Monospace { get; init; }`: The monospace face, id 4 (`FontId.Monospace`).
- `string? MonospaceBold { get; init; }`: The monospace family's bold, id 5 (`FontId.MonospaceBold`), where its file isn't named as the regular's is (`-Bold` for `-Regular`), or is a medium or semibold; left out, it's found by that name.
- `string? MonospaceBoldItalic { get; init; }`: The monospace family's bold italic, id 7, as `UiFontFiles.MonospaceBold` is found.
- `string? MonospaceItalic { get; init; }`: The monospace family's italic, id 6, as `UiFontFiles.MonospaceBold` is found.
- `string? Regular { get; init; }`
- `float Weight { get; init; }`: The regular and italic faces' weight where they are a variable font (440 for Inter, say), held within the font's range; 0 is the font's own. The bold may then be the same file at `UiFontFiles.BoldWeight`.
