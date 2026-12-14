# SystemAnimationClock

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Motion](GpuCs.Motion.md). Sealed class, from `AnimationClock`: Real-time monotonic clock backed by `Stopwatch`. Thread-safe.

- `SystemAnimationClock()`
- `double Now { get; }`
- `double FromStopwatchTimestamp(long timestamp)`
