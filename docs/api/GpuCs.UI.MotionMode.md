# MotionMode

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Enum: How much of a window moves on its own (see `ElementTree.Motion`).

- `Full`: Every change to bounds or paint springs, and a theme change fades. The default.
- `Off`: Only elements with `Animate` move; a theme change switches in one frame.
