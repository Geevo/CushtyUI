# ManualAnimationClock

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Motion](GpuCs.Motion.md). Sealed class, from `AnimationClock`: Deterministic clock for tests and offline rendering. Advanced explicitly.

- `ManualAnimationClock(double start = 0)`: Deterministic clock for tests and offline rendering. Advanced explicitly.
- `double Now { get; }`
- `void Advance(double seconds)`
- `double FromStopwatchTimestamp(long timestamp)`
- `void Set(double time)`
