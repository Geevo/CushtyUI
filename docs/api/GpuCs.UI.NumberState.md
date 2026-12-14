# NumberState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: App-owned state of a `NumberField`: keep one instance per field and pass it on every render. The text being typed is the field's own (`NumberState.Editor`); the tree reads it into `NumberState.Value` when editing ends (Enter, or focus leaving the field), or when it steps, and delivers the field's message if the value changed.

- `NumberState(double value = 0, double min = 0, double max = 100, double step = 1, int decimals = 0)`
- `int Decimals { get; }`
- `TextEditor Editor { get; }`: The text being edited. Typing takes digits, a sign and a decimal point only.
- `double Max { get; }`
- `double Min { get; }`
- `double Step { get; }`
- `double Value { get; private set; }`: The value: within [Min, Max], rounded to `NumberState.Decimals`.
- `bool CanStep(int steps)`: Whether stepping would change the number being edited, accounting for rounding and limits.
- `bool Commit()`: Reads the text: a number becomes the value (clamped and rounded); anything else puts the value back.
- `bool Set(double value)`: Sets the value (clamped and rounded) and shows it; true if it changed.
- `bool StepBy(int steps)`: Adds `steps` steps to what is typed (or to the value, if that isn't a number).
