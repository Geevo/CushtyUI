# PlotSeries

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: Values for `ui.Plot(...)`: a line chart's points, owned by the app and changed in place, so a live chart allocates nothing as it ticks. Value `i` is drawn at `XOf`(i) across the plot and `YOf` up it. Each change bumps `PlotSeries.Version`; the plot sends its points again on the next render only then. Make it once and keep it (a field of the app), not in `Render`.

- `PlotSeries(int capacity)`: Room for `capacity` values (2 to 4096), spread across the plot's width.
- `float Bottom { get; }`: The value at the plot's bottom edge: the one set, or the lowest value.
- `int Capacity { get; }`
- `int Count { get; private set; }`
- `float High { get; }`: The highest value (0 when empty).
- `int Id { get; }`: Process-wide id: a plot shown a different series sends it.
- `float Low { get; }`: The lowest value (0 when empty).
- `int Slots { get; set; }`: How many places across the width (default `PlotSeries.Capacity`): value 0 on the left edge and value Slots - 1 on the right. A day's chart half way through the day has half its slots filled.
- `float Top { get; }`: The value at the plot's top edge: the one set, or the highest value.
- `ReadOnlySpan<float> Values { get; }`
- `int Version { get; private set; }`: Goes up by one with every change.
- `float this[int index] { get; set; }`
- `void Add(float value)`: Adds a value after the last. When full, the oldest goes and the rest move left: a scrolling chart.
- `void Clear()`
- `int IndexAt(float x)`: The value nearest `x` across the plot (0 to 1), or -1 when there are none.
- `void Set(ReadOnlySpan<float> values)`: Replaces all the values (at most `PlotSeries.Capacity` of them).
- `void SetRange(float min, float max)`: The values at the plot's bottom and top edges. NaN (the default) for either: the lowest or highest value, so the line fills the plot's height.
- `float XOf(int index)`: Where value `index` is across the plot: 0 the left edge, 1 the right.
- `float YOf(float value)`: Where `value` is up the plot: 0 the bottom edge, 1 the top.
