# WindowOptions

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Record: How a window opened with `OpenWindow` looks and behaves.

- `WindowOptions()`
- `WindowFrame Frame { get; init; }`: Who draws the frame: the system (title bar, borders, caption buttons), or the app (`WindowFrame.Custom`), with `ui.TitleBar()` and `ui.WindowButtons()`. A custom frame still resizes from its edges.
- `int Height { get; init; }`
- `bool Maximized { get; init; }`: Opens the window maximized; `WindowOptions.Width` and `WindowOptions.Height` are then the size it restores to.
- `int MinHeight { get; init; }`
- `int MinWidth { get; init; }`: The smallest size the user can resize it to, in logical pixels; 0 for no limit.
- `bool Modal { get; init; }`: A dialog: the window that opened it takes no input (pointer, keys, drops, assistive actions) until it closes, and a click there raises the dialog instead. The platform is asked to keep it on top.
- `bool Resizable { get; init; }`
- `string Title { get; init; }`
- `int Width { get; init; }`: Size in logical pixels.
- `int? X { get; init; }`: Where the window's top-left goes, in screen coordinates (`UiContext.RestoredBounds` gives them to save); null for where the system puts it. Ignored on Wayland, where the compositor places every window.
- `int? Y { get; init; }`
