# IWindowFrames

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Interface: Where an app with several windows has them, for accessibility: each window is a root of the semantic tree (a node with no parent), named by its visual id.

- `int ActiveFrame { get; }`: Visual id of the window with keyboard focus, or -1 if none has it.
- `(int X, int Y) FrameOrigin(int frameVisualId)`: Where the window's top-left is on screen (logical px); (0, 0) if unknown (Wayland).
