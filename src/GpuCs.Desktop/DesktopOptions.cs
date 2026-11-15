using GpuCs.Graphics.WebGpu;
using GpuCs.Text.FreeType;

namespace GpuCs.Desktop;

public sealed record DesktopOptions
{
    public string Title { get; init; } = "gpu-cs";
    public int Width { get; init; } = 960;
    public int Height { get; init; } = 640;
    public PresentPacing Pacing { get; init; } = PresentPacing.Fifo;
    /// <summary>Print a one-line frame report every second while frames are being produced.</summary>
    public bool LiveStats { get; init; } = true;
    /// <summary>
    /// Registers fonts beyond the default four (regular, bold, italic, bold italic: ids 0 to 3), such as a serif or a
    /// monospace face for a rich text editor. Called once at start-up; the ids <see cref="FontLibrary.Add"/> returns
    /// are the ones to use, and stay the same in every window.
    /// </summary>
    public Action<FontLibrary>? AddFonts { get; init; }
}
