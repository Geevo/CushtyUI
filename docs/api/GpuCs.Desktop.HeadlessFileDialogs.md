# HeadlessFileDialogs

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Desktop](GpuCs.Desktop.md). Sealed class: File dialogs for a headless host: nothing is shown; requests wait in `HeadlessFileDialogs.Pending` until the test or script answers them (oldest first), as a user would.

- `HeadlessFileDialogs()`
- `int Count { get; }`
- `IReadOnlyList<FileDialog> Pending { get; }`: Dialogs shown and not answered yet, oldest first.
- `FileDialog Answer(params string[] paths)`: Answers the oldest dialog with these paths (the first filter counts as selected); none cancels it.
- `FileDialog Cancel()`: The user dismissed the oldest dialog.
- `FileDialog Fail(string error)`: The oldest dialog could not be shown (no portal, say).
