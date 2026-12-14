# HeadlessOptions

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Desktop](GpuCs.Desktop.md). Record.

- `HeadlessOptions()`
- `bool Accessibility { get; init; }`: Puts the app on the AT-SPI accessibility bus (Linux), so pyatspi or a screen reader can read and drive it while the caller pumps. Off by default: tests don't touch the session's buses unless they ask to.
- `FontLibrary? Fonts { get; init; }`: Fonts for text (the caller keeps ownership). Null: no text is shaped or drawn.
- `WindowFrame Frame { get; init; }`: Who draws the main window's frame (`DesktopOptions.Frame`); a custom one's controls are `HeadlessHost.WindowControls`.
- `FrameStyle? FrameStyle { get; init; }`: The desktop's frame to draw a custom frame as (`FrameStyle.Adwaita`, `Breeze`); null for this desktop's own.
- `int Height { get; init; }`
- `byte[]? Icon { get; init; }`: The app's icon, as `DesktopOptions.Icon`: what a custom frame's title bar shows. An SVG is drawn `HeadlessOptions.IconSize` px square.
- `int IconSize { get; init; }`
- `bool Maximized { get; init; }`: Opens the main window maximized, as `DesktopOptions.Maximized`: `ui.IsMaximized` is true and `HeadlessOptions.Width` and `HeadlessOptions.Height` are the size it restores to. The viewport stays that size.
- `int MinHeight { get; init; }`
- `int MinWidth { get; init; }`: The smallest the app lets its window be (its `DesktopOptions.MinWidth`): `sweep` checks there.
- `bool Render { get; init; }`: Render frames through SDL_GPU into an offscreen texture (needed for `Capture`). False runs the compositor only: layout, motion, hit testing and semantics, with no GPU at all.
- `RendererBackend Renderer { get; init; }`: Which GPU rendering backend to use (`GPUCS_RENDERER=sdlgpu` when Auto).
- `float Scale { get; init; }`
- `int? ShuffleSeed { get; init; }`: Runs the rest of awaiting commands in an order this seed picks rather than the order their tasks finished: those queued together are run shuffled, once each piece of the app's work has its own waiting, so a stale load that lands after a newer one shows up. Null reads `GPUCS_HEADLESS_SHUFFLE` (a seed, or `random` for one picked now); either way the seed is written to the error output, so a failing run can be run again.
- `double StartTime { get; init; }`: Clock time at start (seconds).
- `bool SystemReducedMotion { get; init; }`: Whether the OS asks for reduced motion as the windows start.
- `SystemTheme SystemTheme { get; init; }`: The OS's light or dark preference the windows start with (`SetSystemTheme` changes it).
- `float TextScale { get; init; }`: The OS's text size the windows start with, as a multiple (`SetSystemPreferences` changes it); 1 by default, whatever this machine's is, so a script draws the same everywhere.
- `string Title { get; init; }`: The main window's title (what `windows` lists).
- `int Width { get; init; }`: Viewport size in logical pixels.
- `int? X { get; init; }`: Where the main window's top-left is, as `DesktopOptions.X`; null for unknown.
- `int? Y { get; init; }`
