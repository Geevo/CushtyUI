using GpuCs.Rendering;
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
    /// Opens the main window maximized; <see cref="Width"/> and <see cref="Height"/> are then the size it restores to
    /// (<see cref="WindowOptions.Maximized"/>).
    /// </summary>
    public bool Maximized { get; init; }
    /// <summary>
    /// Where the main window's top-left goes, in screen coordinates; null for where the system puts it. Ignored on
    /// Wayland (<see cref="WindowOptions.X"/>).
    /// </summary>
    public int? X { get; init; }
    public int? Y { get; init; }
    /// <summary>
    /// Who draws the main window's frame: the system, or the app (<see cref="WindowOptions.Frame"/>).
    /// </summary>
    public GpuCs.Platform.WindowFrame Frame { get; init; }
    /// <summary>
    /// The app's identifier for the desktop, reverse-DNS as "org.example.Viewer": on Wayland the windows' app_id and
    /// on X11 their WM_CLASS, which the desktop matches to the app's .desktop file of that name for its name and icon
    /// in the task bar, and groups its windows by. Null for SDL's default, the executable's name.
    /// </summary>
    public string? AppId { get; init; }
    /// <summary>
    /// The windows' icon, in the title bar, the task bar and the window switcher: an encoded image, PNG, SVG or any
    /// other the image decoder reads. An SVG is drawn <see cref="IconSize"/> px square; other images come at their own
    /// size, and the desktop scales them. Null for the system's default. On Wayland it needs a compositor with
    /// xdg-toplevel-icon (KWin has it); elsewhere the icon of the .desktop file <see cref="AppId"/> names is shown.
    /// </summary>
    public byte[]? Icon { get; init; }
    /// <summary>The px an SVG <see cref="Icon"/> is drawn at, square.</summary>
    public int IconSize { get; init; } = 128;
    public PresentPacing Pacing { get; init; } = PacingFromEnvironment();
    /// <summary>Which GPU rendering backend to use (<c>GPUCS_RENDERER=sdlgpu|webgpu</c> when Auto).</summary>
    public RendererBackend Renderer { get; init; } = RendererBackend.Auto;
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
