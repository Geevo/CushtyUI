# IRenderer

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Rendering](GpuCs.Rendering.md). Interface: Thread-affine 2D GPU renderer contract shared by windowed (`RenderLoop`) and offscreen (`HeadlessHost`) hosts.

- `string AdapterName { get; }`
- `long AtlasUploadBytes { get; }`
- `string BackendName { get; }`
- `bool CanBeTransparent { get; }`
- `string? DeviceError { get; }`
- `string? DeviceLossReason { get; }`
- `bool DeviceLost { get; }`
- `int FramesUnfinished { get; }`
- `SampleWindow? GpuTimes { get; set; }`
- `bool GpuTimingSupported { get; }`
- `bool IsOffscreen { get; }`
- `bool IsSoftware { get; }`
- `int LastBackdropBlurs { get; }`
- `int LastBackdropSegments { get; }`
- `int LastLayers { get; }`
- `int LastPasses { get; }`
- `uint MaxTextureSide { get; }`
- `float Origin { get; set; }`
- `int PixelHeight { get; }`
- `int PixelWidth { get; }`
- `string PresentModeName { get; }`
- `string ProviderName { get; }`
- `int QuadBufferGrowths { get; }`
- `bool ResizePending { get; }`
- `string SurfaceFormatName { get; }`
- `bool Transparent { get; set; }`
- `FrameStatus BeginFrame()`
- `void EndFrame(Scene scene, ColorF clear, float scale, GlyphCache? glyphs = null, ImageCache? images = null, Action? beforePresent = null)`
- `void ForceDeviceLoss()`
- `void Prepare(int quadCapacity, GlyphCache? glyphs, ImageCache? images = null)`
- `void ReadPixels(Span<byte> rgba)`
- `void RecreateDevice(AdapterUse use = GpuOnly)`
- `void Resize(int pixelWidth, int pixelHeight)`
