# HeadlessWindowControls

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Desktop](GpuCs.Desktop.md). Sealed class: A headless window's own controls: maximizing and restoring change its state (and tell the app, as the desktop does); minimizing, moves and window menus are counted and recorded.

- `HeadlessWindowControls()`
- `bool CanDragOut { get; set; }`: Whether drags out can begin, true unless a test says otherwise to try a system with none.
- `WindowCapabilities Capabilities { get; set; }`: What the system lets the window do, all of it unless a test says otherwise to play a compositor that won't (a tiling one with no minimise). Setting it tells the app, as a compositor's change does.
- `List<HeadlessDragOut> DragsOut { get; }`: Each drag out of the window the app began, in order, with how to end it.
- `bool IsMaximized { get; internal set; }`
- `List<Vector2> Menus { get; }`: Where the app opened the window menu, in logical px, each time.
- `int Minimized { get; private set; }`
- `int Moves { get; private set; }`: Times the app handed the pointer to the system to move the window.
- `WindowBounds RestoredBounds { get; internal set; }`: The bounds the window was opened with, its size following `Resize` while it isn't maximized.
- `List<string> Titles { get; }`: Each title the app gave the window after it opened, in order.
- `bool BeginDragOut(DragOutData data, Action<DragOutResult> ended)`
- `bool BeginMove()`
- `void Minimize()`
- `void SetTitle(string title)`
- `bool ShowWindowMenu(float x, float y)`
- `void ToggleMaximize()`
