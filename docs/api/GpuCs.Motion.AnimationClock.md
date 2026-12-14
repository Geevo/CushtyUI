# AnimationClock

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Motion](GpuCs.Motion.md). Abstract class: The single time source for animation. Time is seconds as a double since the clock's epoch. Both the application side (stamping commands) and the presentation side (sampling springs) read the same clock, so animations are independent of when frames happen to run.

- `protected AnimationClock()`
- `double Now { get; }`
- `double FromStopwatchTimestamp(long timestamp)`: Converts a `Stopwatch` timestamp into this clock's time base.
