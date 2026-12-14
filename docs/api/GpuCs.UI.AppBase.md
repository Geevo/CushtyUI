# AppBase

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Abstract class: Application-side logic. All callbacks run on the main (application) thread; they describe intent by sending commands through `UiContext` and never touch presentation state.

- `protected AppBase()`
- `bool FollowsSystemTheme { get; }`: Whether the app's colours follow the OS's light or dark preference; false for an app that keeps a theme of its own, which the headless `theme` and `sweep` commands then say rather than check one theme twice.
- `ISemanticActions? SemanticActions { get; }`: What assistive technologies can do to the app's elements, or null if nothing.
- `ISemanticTree? SemanticTree { get; }`: The app's elements as a semantic tree (roles, names, state), or null if it has none.
- `double NextTimer(UiContext ui)`: Optional app timer: return an absolute clock time (seconds) to be woken at, or `Double.PositiveInfinity` for none. Checked after every batch of events.
- `bool OnCloseRequested(UiContext ui)`: The user asked to close the window (its close button, Alt+F4). Return false to keep it open (to ask about unsaved changes first, say); true closes it, which for the main window quits.
- `void OnClosed(UiContext ui)`: The window closed (by the app, the user, its parent closing or quitting). Its context still works, but nothing it sends is shown.
- `void OnEvent(UiContext ui, in PlatformEvent platformEvent)`
- `void OnEventsHandled(UiContext ui)`: Called once after a batch of events (everything pending when the loop woke), before the batch is committed. Work that only needs the latest state (for example re-rendering for a pointer that moved eight times in the batch) belongs here, not in `OnEvent`.
- `void OnFileDialog(UiContext ui, FileDialogResult result)`: A file dialog this window showed (`ShowFileDialog`) was answered.
- `void OnResize(UiContext ui)`: Logical size or DPI scale changed.
- `void OnRest(UiContext ui)`: The window has had no event for `UiContext.RestSeconds`: give back buffers and caches that grew for a busier moment (a long list shown once). Called once each time the window comes to rest.
- `void OnStart(UiContext ui)`: Called once, after the window and renderer exist, before the window is shown.
- `void OnTimer(UiContext ui)`
