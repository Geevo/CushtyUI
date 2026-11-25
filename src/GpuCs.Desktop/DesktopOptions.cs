using GpuCs.Graphics.WebGpu;
using GpuCs.Text.FreeType;

namespace GpuCs.Desktop;

public sealed record DesktopOptions
{
    public string Title { get; init; } = "gpu-cs";
    public int Width { get; init; } = 960;
    public int Height { get; init; } = 640;
    /// <summary>The smallest size the user can resize the main window to; 0 for no limit.</summary>
    public int MinWidth { get; init; }
    public int MinHeight { get; init; }
    /// <summary>
    /// Who draws the main window's frame: the system, or the app (<see cref="WindowOptions.Frame"/>).
    /// </summary>
    public GpuCs.Platform.WindowFrame Frame { get; init; }
    public PresentPacing Pacing { get; init; } = PacingFromEnvironment();
    /// <summary>Print a one-line frame report every second while frames are being produced.</summary>
    public bool LiveStats { get; init; } = true;
    /// <summary>
    /// Registers fonts beyond the default four (regular, bold, italic, bold italic: ids 0 to 3), such as a serif or a
    /// monospace face for a rich text editor. Called once at start-up; the ids <see cref="FontLibrary.Add"/> returns
    /// are the ones to use, and stay the same in every window.
    /// </summary>
    public Action<FontLibrary>? AddFonts { get; init; }
    /// <summary>
    /// The app's own UI faces (ids 0 to 3), in place of the system's; GPUCS_FONT and the others still win.
    /// </summary>
    public UiFontFiles? Fonts { get; init; }

    /// <summary>GPUCS_PACING names a <see cref="PresentPacing"/>; FIFO without it.</summary>
    private static PresentPacing PacingFromEnvironment()
    {
        string? named = Environment.GetEnvironmentVariable("GPUCS_PACING");
        return Enum.TryParse(named, ignoreCase: true, out PresentPacing pacing) ? pacing : PresentPacing.Fifo;
    }
}
