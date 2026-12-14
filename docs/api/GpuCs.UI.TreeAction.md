# TreeAction

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Enum: What the user asked a `TreeView` for: read it in the tree's message.

- `Activate`: Enter, or a double click (the second click only, not a third): open the thing the row stands for.
- `Collapse`: Close the row.
- `Expand`: Open the row: describe its children after it.
- `None`
- `Select`: A row was selected (`TreeState.Selected` is already set).
