# FileFilter

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Readonly struct: A filter in an open or save dialog: a name and file extensions separated by ';' ("png;jpg"), or "*".

- `FileFilter(string Name, string Pattern)`: A filter in an open or save dialog: a name and file extensions separated by ';' ("png;jpg"), or "*".
- `string Name { get; init; }`
- `string Pattern { get; init; }`
- `void Deconstruct(out string Name, out string Pattern)`
