# SemanticState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Enum.

- `Busy`: An image still loading.
- `Checked`: A checkbox that is checked or a switch that is on.
- `ContextMenu`: Has a context menu (`OnContextMenu`): right click, the Menu key or Shift+F10 opens it.
- `Default`: The button Enter presses in its dialog.
- `Disabled`: Turned off with `Disabled()` (its own or an ancestor's): takes no input, not focusable.
- `Draggable`: Can be dragged (`Draggable`).
- `DropTarget`: Takes drops (`OnDrop` or `OnFileDrop`).
- `Expandable`: Opens a menu or list: a select, a menu title or a submenu item.
- `Expanded`: A select whose list is open, or a menu title or submenu item whose menu is.
- `Focusable`: Tab can reach it (clickable, a text field or a slider).
- `Focused`: Keyboard focus is on it.
- `Hovered`
- `Invalid`: An image that failed to load (nothing is drawn), or a field whose value is wrong (`Error`, `Field`).
- `Mixed`: A checkbox that is partly checked (`Checked(null)`).
- `Modal`: The open dialog that holds the keyboard and pointer: what's outside it can't be reached until it shuts.
- `None`
- `Placeholder`: A text field showing its placeholder (its value is empty).
- `Pressed`
- `ReadOnly`: Shows a value that can't be changed here (`ReadOnly()`): takes no input, as disabled, but isn't.
- `SelectableText`: Text inside a `Selectable()` element: it can be selected and copied.
- `Selected`: The selected tab, or the option that is a select's value.
- `Visible`: Some of it is on screen: presented, inside its clips, and not under opacity 0.
