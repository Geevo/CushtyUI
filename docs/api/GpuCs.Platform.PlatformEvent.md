# PlatformEvent

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Struct: Platform-neutral input/window event. Pointer coordinates are logical pixels.

- `PointerButton Button`
- `byte Clicks`: Click count of a `PlatformEventKind.PointerDown` (2 = double click, 3 = triple).
- `bool Continued`: For `PlatformEventKind.DropFile`/`PlatformEventKind.DropText`: more of the same item follows in the next event.
- `float DeltaX`
- `float DeltaY`
- `int EditCursor`: Cursor inside a `PlatformEventKind.TextEditing` composition (UTF-16 index; -1 = at its end).
- `int Height`
- `int Inset`: Resized and Exposed: physical px of transparent margin round the window on each side, part of its surface, where a window with its own frame draws its shadow. `PlatformEvent.Width` and `PlatformEvent.Height` are the window's.
- `int Key`: Platform key code (SDL keycode for the SDL backend; letters are lower-case ASCII).
- `PlatformEventKind Kind`
- `static int MaxText = 64`: Characters carried inline, so text events allocate nothing. Longer commits arrive as several events.
- `KeyModifiers Modifiers`
- `bool Repeat`
- `float Scale`
- `SystemTheme SystemTheme`: For `PlatformEventKind.SystemThemeChanged`: the OS's preference now.
- `PlatformEvent.EventText Text`
- `int TextLength`
- `long Timestamp`: When the OS produced the event, as a `Stopwatch` timestamp.
- `int Width`
- `uint WindowId`: The window the event belongs to (0: none, or the only one). Hosts with several windows route by it.
- `float X`
- `float Y`
- `static ReadOnlySpan<char> GetText(in PlatformEvent input)`: The text of a `PlatformEventKind.TextInput`/`PlatformEventKind.TextEditing` event.
- `int SetText(ReadOnlySpan<char> text)`: Copies up to `PlatformEvent.MaxText` characters in (not splitting a surrogate pair); returns how many were taken.
