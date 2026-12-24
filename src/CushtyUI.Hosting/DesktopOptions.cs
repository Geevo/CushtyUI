using CushtyUI.Rendering;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Hosting;

/// <summary>
/// What the app is to the desktop, the same for all its windows: its id and icon, its fonts, how it draws and when it
/// quits. The main window's own settings are a <c>WindowOptions</c>:
/// <c>DesktopHost.Run(app, new WindowOptions { ... }, new DesktopOptions { ... })</c>.
/// </summary>
public sealed record DesktopOptions
{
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
    /// <summary>
    /// How frames are timed to the display: locked to its refresh unless set here or by <c>CUSHTY_PACING</c>.
    /// </summary>
    public PresentPacing Pacing { get; init; } = PacingFromEnvironment();
    /// <summary>Which GPU rendering backend to use (<c>CUSHTY_RENDERER=sdl</c>, say, when Auto).</summary>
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
    /// The app's own UI faces (ids 0 to 3), in place of the system's; CUSHTY_FONT and the others still win.
    /// </summary>
    public UiFontFiles? Fonts { get; init; }

    /// <summary>
    /// Keeps the app running after its main window closes, while a window of its own
    /// (<c>WindowOptions.Owned</c> false) is still open: it quits when the last window closes. False quits with
    /// the main window, closing the rest.
    /// </summary>
    public bool QuitWhenLastWindowCloses { get; init; }

    /// <summary>
    /// Linux: holds up the computer shutting down for the app, as one whose <c>OnCloseRequested</c> is its own is
    /// held up without asking, for an app that saves as it quits rather than when asked to close. It costs a thread
    /// and a connection to the system bus, so an app with nothing to save leaves it off.
    /// </summary>
    public bool WatchShutdown { get; init; }

    /// <summary>
    /// The language the app shows, a tag such as <c>fr</c>, whatever the system's: its <c>Strings</c> keys in the
    /// best match it ships. Null, the default, takes the system's preferred language (none under <c>--headless</c>,
    /// whose pages show the source language until <c>lang</c>); a page changes it later as a bare <c>Language</c>.
    /// </summary>
    public string? Language { get; init; }

    /// <summary>CUSHTY_PACING names a <see cref="PresentPacing"/>; FIFO without it.</summary>
    private static PresentPacing PacingFromEnvironment()
    {
        string? named = Environment.GetEnvironmentVariable("CUSHTY_PACING");
        return Enum.TryParse(named, ignoreCase: true, out PresentPacing pacing) ? pacing : PresentPacing.Fifo;
    }
}
