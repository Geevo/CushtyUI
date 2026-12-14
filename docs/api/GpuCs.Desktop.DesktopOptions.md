# DesktopOptions

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Desktop](GpuCs.Desktop.md). Record.

- `DesktopOptions()`
- `Action<FontLibrary>? AddFonts { get; init; }`: Registers fonts beyond the default four (regular, bold, italic, bold italic: ids 0 to 3), such as a serif or a monospace face for a rich text editor. Called once at start-up; the ids `Add` returns are the ones to use, and stay the same in every window.
- `string? AppId { get; init; }`: The app's identifier for the desktop, reverse-DNS as "org.example.Viewer": on Wayland the windows' app_id and on X11 their WM_CLASS, which the desktop matches to the app's .desktop file of that name for its name and icon in the task bar, and groups its windows by. Null for SDL's default, the executable's name.
- `UiFontFiles? Fonts { get; init; }`: The app's own UI faces (ids 0 to 3), in place of the system's; GPUCS_FONT and the others still win.
- `WindowFrame Frame { get; init; }`: Who draws the main window's frame: the system, or the app (`WindowOptions.Frame`).
- `int Height { get; init; }`
- `byte[]? Icon { get; init; }`: The windows' icon, in the title bar, the task bar and the window switcher: an encoded image, PNG, SVG or any other the image decoder reads. An SVG is drawn `DesktopOptions.IconSize` px square; other images come at their own size, and the desktop scales them. Null for the system's default. On Wayland it needs a compositor with xdg-toplevel-icon (KWin has it); elsewhere the icon of the .desktop file `DesktopOptions.AppId` names is shown.
- `int IconSize { get; init; }`: The px an SVG `DesktopOptions.Icon` is drawn at, square.
- `bool LiveStats { get; init; }`: Print a one-line frame report every second while frames are being produced.
- `bool Maximized { get; init; }`: Opens the main window maximized; `DesktopOptions.Width` and `DesktopOptions.Height` are then the size it restores to (`WindowOptions.Maximized`).
- `int MinHeight { get; init; }`
- `int MinWidth { get; init; }`: The smallest size the user can resize the main window to; 0 for no limit.
- `PresentPacing Pacing { get; init; }`
- `RendererBackend Renderer { get; init; }`: Which GPU rendering backend to use (`GPUCS_RENDERER=sdlgpu` when Auto).
- `string Title { get; init; }`
- `int Width { get; init; }`
- `int? X { get; init; }`: Where the main window's top-left goes, in screen coordinates; null for where the system puts it. Ignored on Wayland (`WindowOptions.X`).
- `int? Y { get; init; }`
