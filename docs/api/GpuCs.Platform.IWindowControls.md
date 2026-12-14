# IWindowControls

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Interface: What a window can be asked to do by the controls an app draws in place of the system's frame (main thread).

- `bool CanDragOut { get; }`: `BeginDragOut` can work in this window, so a page can offer a drag out, or skip preparing files for one, before it asks: false where the platform has no drag source.
- `WindowCapabilities Capabilities { get; }`: What the system lets the window do, where it says (a Wayland compositor's `wm_capabilities`); all of it elsewhere. `ui.WindowButtons()` draws no minimise or maximise button the window can't use.
- `bool IsMaximized { get; }`
- `WindowBounds RestoredBounds { get; }`: Where the window goes back to when it is restored: while it is maximized, minimized or full screen, the bounds it had before; otherwise the bounds it has.
- `bool BeginDragOut(DragOutData data, Action<DragOutResult> ended)`: Hands the pointer, held after a left press in the window, to the system to drag `data` out to another app, as a file manager drags files. The system draws the drag until the button is released; the app gets no release, and `ended` is called, on any thread, with what the target did. False where the platform can't, and then `ended` is never called.
- `bool BeginMove()`: Hands the pointer to the system to move the window, while the left button is held after a press in the window. The system moves the window until the button is released (snapping to edges where it does); the app gets no release. False where it can't.
- `void Minimize()`
- `void SetMaximizeButton(RectF rect)`: Where the app's maximise button is, in the window's logical px, or an empty rectangle for none. Windows 11 shows its snap layouts while the pointer rests on a window's maximise button, so the window answers that the point is one; the app still gets the pointer there as its own (hover, press, click). Nothing elsewhere.
- `void SetTitle(string title)`: Renames the window, as the title bar, the task switcher and the window list show it.
- `bool ShowWindowMenu(float x, float y)`: The system's window menu (move, size, keep above, close) at a point in the window, logical px.
- `void ToggleMaximize()`: Maximises the window, or restores it when it is maximised.
