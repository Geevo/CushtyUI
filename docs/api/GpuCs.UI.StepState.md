# StepState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Class: A move by steps on an element with `OnStep`: the arrow keys (one step), Page Up and Page Down (ten), Home and End (to the start or the end), or a screen reader's increment, decrement or value.

- `StepState()`
- `KeyModifiers Modifiers { get; internal set; }`: Modifier keys held (Shift may mean a finer step).
- `int Steps { get; internal set; }`: Steps to move: positive towards the end (right, up, or down on a vertical stepper), negative back.
- `double Target { get; internal set; }`: The value a screen reader asked for, or NaN (keys and increments). `StepState.Steps` is the same move in whole steps.
- `bool ToEnd { get; internal set; }`: End: go to the end.
- `bool ToStart { get; internal set; }`: Home: go to the start.
- `double Apply(double value, double min, double max, double step)`: The new value for a control that keeps one between `min` and `max`, moving by `step`: the target if a screen reader set one, otherwise the steps, clamped.
- `protected bool OnStep()`: Runs after the fields are filled, before the message goes to `Update`. Return false to send no message (nothing changed). The key is used either way.
