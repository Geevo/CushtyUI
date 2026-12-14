# PresentPacing

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Rendering](GpuCs.Rendering.md). Enum.

- `Fifo`: Vsync-locked FIFO. Always supported; paces the render loop to the display refresh. On Windows, where DWM's timing paces the frames to its refreshes, presented as Mailbox instead, which reaches the screen a refresh or two sooner; `GPUCS_PACING=fifo` keeps FIFO there.
- `Immediate`: No vsync (benchmarking only; may tear).
- `Mailbox`: Lowest latency without tearing when supported (falls back to Fifo).
