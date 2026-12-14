# SplitState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: App-owned position of a `Split`'s divider: keep one instance per splitter and pass it on every render. The element tree writes `SplitState.Position` as the user drags the divider or presses keys.

- `SplitState(float position = 240, float minFirst = 80, float minSecond = 80, float maxFirst = Infinity, float maxSecond = Infinity, SplitPane sized = First)`: `position` is the size of the pane `sized` names: the first by default, or the second, which then keeps its size as the window changes while the first takes the rest (a preview pane beside a list). Each pane stays between its minimum and its maximum (none by default); where they can't both hold, the minimums win.
- `PointerDrag DividerDrag { get; }`: The divider's pointer handling, for `OnDrag`: the divider stays under the point where it was taken.
- `StepState DividerSteps { get; }`: The divider's keys, for `OnStep`: 10 px per arrow (Shift: 1 px), Home and End to the ends.
- `float Max { get; internal set; }`: The largest `SplitState.Shown` the last layout allowed.
- `float MaxFirst { get; }`: The first pane's largest size.
- `float MaxSecond { get; }`: The second pane's largest size.
- `float Min { get; internal set; }`: The smallest `SplitState.Shown` the last layout allowed.
- `float MinFirst { get; }`: The first pane's smallest size.
- `float MinSecond { get; }`: The second pane's smallest size.
- `float Position { get; set; }`: The size along the split, in logical px, of the pane `SplitState.Sized` names, as the user (or the app) last set it. Layout keeps it between the minimums and maximums, so a window too small for it shows less and the size comes back when the window grows.
- `float Shown { get; internal set; }`: The first pane's size as last laid out: where the divider is.
- `SplitPane Sized { get; }`: Which pane `SplitState.Position` sizes; the other takes the rest.
- `bool Set(float position)`: Moves the divider to make the first pane `position` long (clamped to what the last layout allows), keeping `SplitState.Position` as the size of the pane it names; returns true if it moved.
