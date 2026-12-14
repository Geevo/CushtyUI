# SliderState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: App-owned value of a `Slider`: keep one instance per slider and pass it on every render. The element tree writes `SliderState.Value` as the user drags or presses keys.

- `SliderState(float min = 0, float max = 1, float value = 0, float step = 0)`
- `PointerDrag Drag { get; }`: The slider's pointer handling, for `OnDrag`: the knob's centre follows the pointer along the element's width, inset by half a knob at each end. Use it to give a slider of your own look the same feel.
- `float Fraction { get; }`: Position of the value along the track, 0 to 1.
- `bool Held { get; private set; }`: Whether the pointer holds the slider: from the press until it lets go.
- `float KeyStep { get; }`: The step arrow keys move by: `SliderState.Step`, or 1/100 of the range if continuous.
- `static float KnobSize = 16`: The knob's diameter the drag insets the track by (`Ui.SliderKnob`).
- `float Max { get; }`
- `float Min { get; }`
- `float Step { get; }`: Values snap to multiples of this from `SliderState.Min` (0 = continuous).
- `StepState Steps { get; }`: The slider's keys, for `OnStep`: `SliderState.KeyStep` per arrow, ten per Page key, Home and End to the ends.
- `float Value { get; set; }`: The current value, clamped to [Min, Max] and snapped to `SliderState.Step`.
- `bool Set(float value)`: Sets the value; returns true if it changed.
