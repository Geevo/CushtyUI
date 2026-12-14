# PlatformEventKind

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Enum.

- `Activated`: The window got keyboard focus (it is the active window).
- `CloseRequested`
- `Deactivated`: The window lost keyboard focus.
- `DisplayChanged`: The window is now on another display (or, on Wayland, on its first one once shown).
- `DropBegin`: Something is being dragged into the window from another app.
- `DropComplete`: The drag from another app ended: dropped (after its DropFile/DropText events) or left the window.
- `DropFile`: A dropped file's path (`GetText`). Paths longer than `PlatformEvent.MaxText` arrive in pieces: `PlatformEvent.Continued` says more of the same path follows.
- `DropPosition`: The drag from another app is at (X, Y).
- `DropText`: Dropped text, in pieces like `PlatformEventKind.DropFile`.
- `Exposed`: The platform needs a frame at the current size (`PlatformEvent.Width`/ `PlatformEvent.Height` in physical pixels). Hosts present one even when nothing changed; interactive resizes stall without it.
- `FontsChanged`: The system's fonts changed and characters that had no font may have one now (a font installed while the app runs): text is laid out again. Sent as a window is activated, or as it comes to rest, when it happened.
- `Hidden`
- `KeyDown`
- `KeyUp`
- `None`
- `PointerDown`
- `PointerLeave`
- `PointerMove`
- `PointerUp`
- `PresentationChanged`: Sent by the host when the render thread moved content on its own (scrolling), so what is under the pointer may have changed without the pointer moving.
- `Quit`
- `Resized`: Pixel size and/or DPI scale changed. `PlatformEvent.Width`/`PlatformEvent.Height` are physical pixels.
- `Shown`
- `SystemPreferencesChanged`: The OS's reduced motion or text size changed (`UiContext.SystemReducedMotion`, `TextScale`). Sent to every window.
- `SystemThemeChanged`: The OS switched between light and dark (`PlatformEvent.SystemTheme`). Sent to every window.
- `TextEditing`: IME composition in progress: `GetText` is the whole uncommitted string (empty = composition ended) and `PlatformEvent.EditCursor` the cursor inside it.
- `TextInput`: Committed text (typing, an IME commit, a dead-key result): `GetText`. Only while text input is on.
- `TouchCancel`: The touch was taken away (by the system, for a gesture of its own): nothing it began happens.
- `TouchDown`: A finger touched the screen at (X, Y), the first while none was down; others are left out. The host turns touches into taps (clicks) and pans (scrolls) with `TouchGestures`; platforms send no pointer events for the touch.
- `TouchMove`: The finger moved to (X, Y).
- `TouchUp`: The finger was lifted at (X, Y).
- `Wake`: Nothing happened in the window: something outside the event queue (the accessibility bridge) asked the app thread to run. Hosts look at it after the batch.
- `Wheel`: Wheel or trackpad scroll at (X, Y); `PlatformEvent.DeltaX`/`PlatformEvent.DeltaY` are logical px (positive = content moves up/left).
- `WindowStateChanged`: The window was maximized or restored, or became active or inactive: what a title bar the app draws itself shows (`UiContext.IsMaximized`, `IsActive`). Sent by the host after the event that changed it.
