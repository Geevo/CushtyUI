# FrameStats

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Diagnostics](GpuCs.Diagnostics.md). Sealed class: Per-frame measurements gathered on the render thread.

- `FrameStats()`
- `long AllocatingFrames`: Frames (after warm-up) whose body allocated > 0 managed bytes.
- `SampleWindow CpuMs { get; }`: CPU time from frame start (after vsync acquire) to submit+present returning.
- `long DeferredForBatch`: Times the render loop held a frame back because a batch larger than the ring was mid-stream.
- `int DeviceLosses`: GPU devices lost and replaced, and how long the last replacement took (dispose to first present).
- `long FrameAllocatedBytes`: Managed bytes allocated on the render thread inside frame bodies, cumulative.
- `long FramesRendered`
- `bool GpuTimingSupported`: Whether the device supports timestamp queries, so `FrameStats.GpuUs` is being filled.
- `SampleWindow GpuUs { get; }`: GPU time of the frame's render pass in microseconds, from timestamp queries (empty when unsupported).
- `long GrowthBytes`
- `long GrowthFrames`: The subset of `FrameStats.AllocatingFrames` in which some storage grew to a new high-water mark (scene quads, GPU quad buffer, glyph atlas, compositor visuals), and the bytes they allocated. Growth is one-time per size; any allocation outside it is steady-state churn.
- `long IdleWakeups`
- `SampleWindow InputLatencyMs { get; }`: Input event timestamp → present() returned, for frames triggered by input.
- `long InputsWithoutPresent`: Input-stamped command batches that changed nothing visible, so had no present to time.
- `SampleWindow IntervalMs { get; }`: Wall time between consecutive presents while continuously animating.
- `long RecoveryAtlasBytes`: Glyph atlas bytes uploaded while recovering from device losses, all losses together.
- `SampleWindow RecoveryMs { get; }`
- `int SceneQuadCapacity`: Capacity reached by the last growth, for the summary.
- `void Reset()`: Starts the measurements over: every window and count, not what the device supports, the scene's capacity or the device losses. Call it from the thread that records them (RenderLoop.RequestStatsReset asks it to).
