# PointerDrag

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Class: A press, the moves while held and the release on an element with `OnDrag`. Keep one per control (app state, passed on every render). The element holds the pointer from press to release: nothing else hovers or scrolls meanwhile. Moves are delivered at most once per presented frame, the last one winning.

- `PointerDrag()`
- `RectF Bounds { get; internal set; }`: The element's rectangle in the window when it was pressed.
- `bool Cancelled { get; internal set; }`: On Up: the drag was given up (Escape, the window lost the pointer, or the element went, was disabled or had a modal opened over it), not released over the window.
- `int Clicks { get; internal set; }`: 1 for a single press, 2 for the second of a double click, and so on.
- `bool Held { get; }`: True from the press until the release.
- `KeyModifiers Modifiers { get; internal set; }`: Modifier keys held at the press.
- `DragPhase Phase { get; internal set; }`: Down, Move or Up; Up until the first press, so a drag never pressed isn't held.
- `Vector2 Point { get; internal set; }`: The pointer in the element's own space (0,0 is its top left; transforms such as a rotation are undone).
- `Vector2 Size { get; internal set; }`: The element's size as presented.
- `Vector2 StartPoint { get; internal set; }`: Where the press was, in the element's own space.
- `Vector2 StartWindowPoint { get; internal set; }`: Where the press was, in the window.
- `Vector2 Travel { get; }`: How far the pointer has gone since the press, in window px.
- `Vector2 WindowPoint { get; internal set; }`: The pointer in the window, in logical px.
- `protected bool OnDrag()`: Runs after the fields are filled, before the message goes to `Update`. Return false to send no message (nothing changed). The default sends every press, move and release.
- `protected void Redraw()`: From `OnDrag`: describe the window again without sending a message, for a look that follows the hold itself (a slider's knob turning to a droplet while held) rather than the app's state.
