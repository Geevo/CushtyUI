# TransitionKind

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Enum: How an element that replaces another under the same morph key takes its place.

- `Fade`: The old one fades out as the new one fades in, in place.
- `Morph`: The new element's box springs from where the old one was; their contents cross-fade. The default.
- `None`: The new one is there at once and the old one is gone.
- `Push`: The new one comes in from beyond an edge and pushes the old one out past the other, with no fade.
- `Slide`: The new one slides a short way in from an edge as it fades in; the old one slides on and fades out.
- `Zoom`: The new one grows into place as it fades in and the old one grows on and fades out (or both shrink).
