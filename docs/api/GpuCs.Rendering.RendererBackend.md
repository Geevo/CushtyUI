# RendererBackend

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Rendering](GpuCs.Rendering.md). Enum: Which GPU rendering backend to use.

- `Auto`: Selects the default backend (or `GPUCS_RENDERER` if set).
- `SdlGpu`: SDL3 GPU (`SDL_GPU`) backend (D3D12 / Vulkan / Metal).
