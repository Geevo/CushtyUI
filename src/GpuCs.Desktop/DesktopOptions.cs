using GpuCs.Graphics.WebGpu;

namespace GpuCs.Desktop;

public sealed record DesktopOptions
{
    public string Title { get; init; } = "gpu-cs";
    public int Width { get; init; } = 960;
    public int Height { get; init; } = 640;
    public PresentPacing Pacing { get; init; } = PresentPacing.Fifo;
    /// <summary>Print a one-line frame report every second while frames are being produced.</summary>
    public bool LiveStats { get; init; } = true;
}
