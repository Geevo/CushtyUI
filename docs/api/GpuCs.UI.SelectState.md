# SelectState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: App-owned state of a `Select`: keep one instance per select and pass it on every render. The element tree opens and closes the list itself (no message) and writes `SelectState.Selected` when an option is picked, then delivers the select's message.

- `SelectState(int selected = 0)`: App-owned state of a `Select`: keep one instance per select and pass it on every render. The element tree opens and closes the list itself (no message) and writes `SelectState.Selected` when an option is picked, then delivers the select's message.
- `bool IsOpen { get; internal set; }`: The list is open.
- `int Selected { get; set; }`: Index of the selected option.
- `void BindOptions(SelectOption[] options)`: Binds the current render's options for keyboard navigation and type-ahead.
- `void Close()`: Closes the list (for an app that wants to, say on a shortcut).
