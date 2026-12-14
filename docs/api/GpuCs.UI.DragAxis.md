# DragAxis

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Enum: Which way a drag source moves: anywhere, or held to a line (`Draggable(payload, axis)`).

- `Both`: Anywhere in the window.
- `Horizontal`: Left and right only, inside the source's parent: tabs along a strip.
- `Vertical`: Up and down only, inside the source's parent: rows in a list.
