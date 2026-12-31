using CushtyUI.Diagnostics;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI.Rendering;

/// <summary>Which GPU rendering backend to use.</summary>
public enum RendererBackend : byte
{
    /// <summary>
    /// The one <c>CUSHTY_RENDERER</c> names (<c>d3d11</c>, <c>vulkan</c>, <c>gles</c> or <c>metal</c>), or else the
    /// default: D3D11 on Windows, with Vulkan where it can't start; Vulkan on Linux, with OpenGL ES where Vulkan has
    /// no GPU; Metal on macOS.
    /// </summary>
    Auto,
    /// <summary>D3D11 itself, on Windows, where it's the default.</summary>
    D3D11,
    /// <summary>Vulkan itself: the default on Linux, and on Windows where D3D11 can't start.</summary>
    Vulkan,
    /// <summary>
    /// OpenGL ES 3.0 through EGL, on Linux in CushtyUI's own windows: where Vulkan can't start, or
    /// <c>CUSHTY_RENDERER=gles</c>.
    /// </summary>
    Gles,
    /// <summary>Metal itself, on macOS, where it's the default.</summary>
    Metal,
}

/// <summary>How frames are timed to the display.</summary>
public enum PresentPacing
{
    /// <summary>
    /// Vsync-locked FIFO. Always supported; paces the render loop to the display refresh. On Windows, where DWM's
    /// timing paces the frames to its refreshes, presented as Mailbox instead, which reaches the screen a refresh or
    /// two sooner; <c>CUSHTY_PACING=fifo</c> keeps FIFO there.
    /// </summary>
    Fifo,
    /// <summary>Lowest latency without tearing when supported (falls back to Fifo).</summary>
    Mailbox,
    /// <summary>No vsync (benchmarking only; may tear).</summary>
    Immediate,
}

internal enum FrameStatus
{
    Presented,
    Skipped,
    SurfaceReconfigured,
    DeviceLost,
}

/// <summary>What an API finds to draw on, asked before a renderer is made (the renderers' <c>Probe</c>).</summary>
public enum AdapterKind : byte
{
    /// <summary>Nothing: the API isn't here, or has no device that draws.</summary>
    None,
    /// <summary>The CPU only: Mesa's lavapipe for Vulkan, llvmpipe or softpipe for OpenGL ES.</summary>
    Software,
    /// <summary>A GPU.</summary>
    Hardware,
}

/// <summary>What a renderer's device may run on.</summary>
public enum AdapterUse : byte
{
    /// <summary>The GPU that drives the display, or a CPU adapter when there is nothing else.</summary>
    Display,
    /// <summary>A GPU only: a CPU adapter is refused, as after a resume while the GPU isn't awake yet.</summary>
    GpuOnly,
    /// <summary>A CPU adapter, chosen on purpose after repeated device losses, or the GPU when there is none.</summary>
    Software,
}

/// <summary>
/// Thread-affine 2D GPU renderer contract shared by windowed (<c>RenderLoop</c>) and offscreen
/// (<c>HeadlessHost</c>) hosts.
/// </summary>
internal interface IRenderer : IDisposable
{
    string AdapterName { get; }
    string BackendName { get; }
    string ProviderName { get; }
    string PresentModeName { get; }
    string SurfaceFormatName { get; }

    string? DeviceError { get; }
    bool DeviceLost { get; }
    string? DeviceLossReason { get; }
    bool IsSoftware { get; }

    /// <summary>
    /// Whether presenting holds the render thread to the screen's rate by itself. Where it doesn't, the host has to
    /// keep frames from being made faster than they are shown.
    /// </summary>
    bool PresentWaits => true;

    /// <summary>
    /// The longest side of a BC1, BC3 or BC7 picture it can draw as it is, in pixels. 0 where the GPU can't read them,
    /// and they are unpacked into the atlas instead.
    /// </summary>
    uint LargestBlockImage => 0;

    bool IsOffscreen { get; }
    bool CanBeTransparent { get; }
    bool Transparent { get; set; }
    float Origin { get; set; }

    int PixelWidth { get; }
    int PixelHeight { get; }
    bool ResizePending { get; }
    uint MaxTextureSide { get; }

    /// <summary>Whether the renderer can give an app a native target for a GPU surface.</summary>
    bool SupportsSurfaces => false;

    bool GpuTimingSupported { get; }
    SampleWindow? GpuTimes { get; set; }

    long AtlasUploadBytes { get; }
    int QuadBufferGrowths { get; }
    int LastLayers { get; }
    int LastPasses { get; }
    int LastBackdropSegments { get; }
    int LastBackdropBlurs { get; }
    int FramesUnfinished { get; }

    void Resize(int pixelWidth, int pixelHeight);
    void Prepare(int quadCapacity, GlyphCache? glyphs, ImageCache? images = null);
    FrameStatus BeginFrame();
    void EndFrame(
        Scene.Scene scene,
        ColorF clear,
        float scale,
        GlyphCache? glyphs = null,
        ImageCache? images = null,
        Action? beforePresent = null);
    void ReadPixels(Span<byte> rgba);
    void RecreateDevice(AdapterUse use = AdapterUse.GpuOnly);
    void ForceDeviceLoss();

    /// <summary>
    /// Lets go of what the window is drawn into (null), so its owner may take it away, or draws into another from the
    /// next frame. The device and all that's on it stay. Between frames, and for the renderers whose windows can
    /// lose theirs: Vulkan's, on Android.
    /// </summary>
    void ChangeSurface(NativeSurface? surface) => throw new NotSupportedException();

    /// <summary>
    /// Lets go of what is as large as the window (its frames on the way to the screen, and the textures glass and
    /// faded groups are drawn in) while the window is hidden, for days perhaps. The next frame makes them again. The
    /// device and all else that's on it stay. Between frames; a renderer that isn't used for apps' windows keeps them.
    /// </summary>
    void ReleaseWindowSized()
    {
    }
}
