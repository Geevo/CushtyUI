# IFileDialogHost

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Interface: Native file dialogs. `Show` is called on the app thread and returns at once; the result comes back later through the host (on the app thread, as a call to the app that asked).

- `void Show(FileDialog dialog, int id, Action<FileDialogResult> done)`: Shows the dialog over the window; `done` may be called on any thread.
