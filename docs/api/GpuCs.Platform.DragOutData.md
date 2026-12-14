# DragOutData

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Record: What a drag out of the window to another app carries: files, as a file manager's drag does, and text. Another app reads the files as a list of `file://` addresses, as text too: an app that reads a drop's text before its files, as SDL's does, still finds files in it. Text alone goes as text.

- `DragOutData(IReadOnlyList<string> Files, string? Text = null)`: What a drag out of the window to another app carries: files, as a file manager's drag does, and text. Another app reads the files as a list of `file://` addresses, as text too: an app that reads a drop's text before its files, as SDL's does, still finds files in it. Text alone goes as text.
- `DragOutActions Actions { get; init; }`: What the target may do; copy, or copy or move.
- `IReadOnlyList<string> Files { get; init; }`
- `string? Text { get; init; }`
- `void Deconstruct(out IReadOnlyList<string> Files, out string? Text)`
- `static DragOutData FromFiles(params string[] paths)`: Files from their full paths.
- `static DragOutData FromText(string text)`: Text alone, as a word dragged from a field.
- `string PlainText()`: What a target that takes text gets: the text, or with files their addresses as `UriList` has them.
- `string UriList()`: The files as `text/uri-list` wants them: one `file://` address a line, each ended by CR LF, with everything but unreserved characters and `/` escaped as UTF-8 `%XX`.
