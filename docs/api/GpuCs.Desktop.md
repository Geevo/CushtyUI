# GpuCs.Desktop

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

- [DesktopHost](GpuCs.Desktop.DesktopHost.md), static class: Runs a `AppBase` in an SDL3 window rendered with SDL_GPU.
- [DesktopOptions](GpuCs.Desktop.DesktopOptions.md), record
- [HeadlessDragOut](GpuCs.Desktop.HeadlessDragOut.md), sealed class: A drag out a headless app began: what it carries, and `End` to finish it as a target would, as the system does on another thread.
- [HeadlessFileDialogs](GpuCs.Desktop.HeadlessFileDialogs.md), sealed class: File dialogs for a headless host: nothing is shown; requests wait in `HeadlessFileDialogs.Pending` until the test or script answers them (oldest first), as a user would.
- [HeadlessHost](GpuCs.Desktop.HeadlessHost.md), sealed class: Runs a `AppBase` with no window, display or second thread: events go in through the same dispatch the desktop host uses, and each `Pump` applies the app's commands to the compositor and produces a frame at the manual clock's time.
- [HeadlessOptions](GpuCs.Desktop.HeadlessOptions.md), record
- [HeadlessScript](GpuCs.Desktop.HeadlessScript.md), static class: Runs any app headless from a line-based script, so a person or an agent can drive it and look at it with no window: `MyApp --headless script.txt`, `MyApp --headless -c "check; shot page.png"` for commands on the command line (separated by `;`), or `--headless` alone (or `--headless -`) to read commands from stdin one at a time.
- [HeadlessTextInput](GpuCs.Desktop.HeadlessTextInput.md), sealed class: Text input for a headless host: records what the app asked for and keeps an in-memory clipboard.
- [HeadlessWindowControls](GpuCs.Desktop.HeadlessWindowControls.md), sealed class: A headless window's own controls: maximizing and restoring change its state (and tell the app, as the desktop does); minimizing, moves and window menus are counted and recorded.
