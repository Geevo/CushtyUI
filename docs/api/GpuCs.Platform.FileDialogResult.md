# FileDialogResult

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Record: What the user picked in a file dialog.

- `FileDialogResult(int Id, string[] Paths, int Filter, string? Error)`: What the user picked in a file dialog.
- `bool Cancelled { get; }`
- `string? Error { get; init; }`: Why the dialog could not be shown, or null.
- `int Filter { get; init; }`: Index of the filter the user had selected, or -1 if unknown.
- `int Id { get; init; }`: The request it answers (returned when it was shown).
- `string? Path { get; }`: The first chosen path, or null.
- `string[] Paths { get; init; }`: The chosen files or folders; empty if the user cancelled or it failed.
- `void Deconstruct(out int Id, out string[] Paths, out int Filter, out string? Error)`
