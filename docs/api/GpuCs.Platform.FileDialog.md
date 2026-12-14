# FileDialog

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Record: What a native file dialog asks for.

- `FileDialog()`
- `bool AllowMany { get; init; }`: Allow several files (Open) or folders (Folder).
- `FileFilter[] Filters { get; init; }`: Filters for Open and Save; empty means every file.
- `FileDialogKind Kind { get; init; }`
- `string? Location { get; init; }`: Folder (or for Save, file) to start in; null leaves it to the platform.
- `string? Title { get; init; }`: The dialog's title; null leaves the platform's.
