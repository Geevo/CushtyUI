# DesktopHost

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Desktop](GpuCs.Desktop.md). Static class: Runs a `AppBase` in an SDL3 window rendered with SDL_GPU.

- `int Run(AppBase app, DesktopOptions? options = null)`: Must be called from the process main thread. Returns when the app quits (or its main window closes). On Windows the loop runs in a single-threaded apartment, which OLE drag and drop needs to take files and text dragged in from other apps, and .NET's main thread is a multi-threaded one unless `Main` says otherwise (an app written with top-level statements can't): if the caller isn't in one, this runs the loop on a thread that is, and waits for it.
