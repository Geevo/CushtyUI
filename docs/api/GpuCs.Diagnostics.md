# GpuCs.Diagnostics

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

- [FrameStats](GpuCs.Diagnostics.FrameStats.md), sealed class: Per-frame measurements gathered on the render thread.
- [ImageDiff](GpuCs.Diagnostics.ImageDiff.md), readonly struct: Result of comparing two images with a per-channel tolerance.
- [Percentiles](GpuCs.Diagnostics.Percentiles.md), readonly struct: Percentile summary of a window of samples (milliseconds unless noted).
- [Png](GpuCs.Diagnostics.Png.md), static class: Minimal PNG encoder and decoder for test images (8-bit RGBA and RGB, non-interlaced), built on the runtime's zlib: no native dependency.
- [ResizeTrace](GpuCs.Diagnostics.ResizeTrace.md), static class: GPUCS_TRACE_RESIZE=1: timestamped log of the live-resize path (OS window events → app update → viewport command → surface reconfigure → present), on the performance counter's milliseconds, which every thread and process shares (a screen capture taken outside the app sorts in with it), written out by `TraceWriter` so no thread waits on the output.
- [RgbaImage](GpuCs.Diagnostics.RgbaImage.md), sealed class: An 8-bit RGBA image: rows top to bottom, 4 bytes per pixel.
- [SampleWindow](GpuCs.Diagnostics.SampleWindow.md), sealed class: A fixed-capacity sample window with allocation-free percentile queries.
- [StringBuilderNumbers](GpuCs.Diagnostics.StringBuilderNumbers.md), static class: Allocation-free number formatting into a `StringBuilder`.
- [TraceWriter](GpuCs.Diagnostics.TraceWriter.md), sealed class: Writes diagnostic lines from a thread of its own, so the thread that draws never waits on the terminal, a pipe or a file: a line is copied into a ring and written out as it arrives.
