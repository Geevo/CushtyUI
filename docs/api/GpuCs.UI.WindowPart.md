# WindowPart

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Enum: What an element is to a window the app draws its own frame for (`WindowFrame.Custom`): the bar that moves the window, or one of its caption buttons. The host does what the system's frame would with them.

- `Close`: A click closes the window, as the system's close button does (the app's `OnCloseRequested` decides).
- `Maximize`: A click maximizes the window, or restores it when maximized.
- `Menu`: The app's icon at the start of the title bar, as Breeze puts it (KWin's ButtonsOnLeft M): a click opens the window menu below it.
- `Minimize`: A click minimizes the window.
- `None`
- `TitleBar`: Dragging it moves the window, a double click maximizes or restores it, a right click opens the window menu.
