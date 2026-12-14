# AdapterUse

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Rendering](GpuCs.Rendering.md). Enum: What a renderer's device may run on.

- `Display`: The GPU that drives the display, or a CPU adapter when there is nothing else.
- `GpuOnly`: A GPU only: a CPU adapter is refused, as after a resume while the GPU isn't awake yet.
- `Software`: A CPU adapter, chosen on purpose after repeated device losses, or the GPU when there is none.
