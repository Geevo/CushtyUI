# ResizeTrace

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Diagnostics](GpuCs.Diagnostics.md). Static class: GPUCS_TRACE_RESIZE=1: timestamped log of the live-resize path (OS window events → app update → viewport command → surface reconfigure → present), on the performance counter's milliseconds, which every thread and process shares (a screen capture taken outside the app sorts in with it), written out by `TraceWriter` so no thread waits on the output. Diagnostics only: it allocates when enabled and costs one static bool check when not.

- `bool Enabled`
- `void Log(string thread, string message)`
