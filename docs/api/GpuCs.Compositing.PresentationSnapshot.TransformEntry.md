# PresentationSnapshot.TransformEntry

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Compositing](GpuCs.Compositing.md). Readonly struct: A presented transform: window to the visuals' own space and back, and the window clip outside it.

- `TransformEntry(Matrix3x2 ToLocal, Matrix3x2 ToScreen, RectF ScreenClip)`: A presented transform: window to the visuals' own space and back, and the window clip outside it.
- `RectF ScreenClip { get; init; }`
- `Matrix3x2 ToLocal { get; init; }`
- `Matrix3x2 ToScreen { get; init; }`
- `void Deconstruct(out Matrix3x2 ToLocal, out Matrix3x2 ToScreen, out RectF ScreenClip)`
