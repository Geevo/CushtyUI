# AppWindow

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: A window of the app. The first is opened by the host; others with `OpenWindow`. Each has its own `AppBase`, `UiContext` and render thread; all of them run their app callbacks on the one app thread, so windows can call each other directly.

- `AppBase App { get; }`
- `bool IsActive { get; internal set; }`: Has keyboard focus (as the platform last said).
- `bool IsMain { get; }`
- `bool IsOpen { get; internal set; }`: From `OpenWindow` until it is closed (by the app, the user or its parent closing).
- `int ModalChildren { get; internal set; }`: Modal children open now: while above zero this window takes no input.
- `WindowOptions Options { get; }`
- `AppWindow? Parent { get; }`: The window that opened this one; null for the main window.
- `string Title { get; internal set; }`: What the window is called now: `WindowOptions.Title`, or what the page names it with `ui.WindowTitle(text)`. Screen readers name the window by it too.
- `UiContext? Ui { get; internal set; }`: The window's context, once it has opened (after the batch that asked for it).
- `void Close()`: Closes the window after the current batch of events (its children too). Closing the main window quits.
- `void Raise()`: Brings the window to the front and asks for keyboard focus (the desktop may only flash it).
