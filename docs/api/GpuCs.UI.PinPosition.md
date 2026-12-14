# PinPosition

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: Where a pinned element sits inside its parent's padding (its content box, not CSS's padding box), `pin: (Align.End, Align.Start)`, then moved by `PinPosition.Dx` and `PinPosition.Dy`: `pin: (Align.Center, Align.End, 0, -14)` is a "jump to latest" button over the bottom of a list. A negative offset reaches back into the padding: a row padded 40 on the left draws a guide line 10 from its edge with `pin: (Align.Start, Align.Start, -30, 0)`.

- `PinPosition(Align X, Align Y, float Dx = 0, float Dy = 0)`: Where a pinned element sits inside its parent's padding (its content box, not CSS's padding box), `pin: (Align.End, Align.Start)`, then moved by `PinPosition.Dx` and `PinPosition.Dy`: `pin: (Align.Center, Align.End, 0, -14)` is a "jump to latest" button over the bottom of a list. A negative offset reaches back into the padding: a row padded 40 on the left draws a guide line 10 from its edge with `pin: (Align.Start, Align.Start, -30, 0)`.
- `float Dx { get; init; }`
- `float Dy { get; init; }`
- `Align X { get; init; }`
- `Align Y { get; init; }`
- `void Deconstruct(out Align X, out Align Y, out float Dx, out float Dy)`
