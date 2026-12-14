# PathStroke

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Readonly struct: A path's stroke: width in view-box units; 0 = the path is filled.

- `PathStroke(float Width, LineCap Cap = Butt, LineJoin Join = Miter, float MiterLimit = 4)`: A path's stroke: width in view-box units; 0 = the path is filled.
- `LineCap Cap { get; init; }`
- `bool IsFill { get; }`
- `LineJoin Join { get; init; }`
- `float MiterLimit { get; init; }`
- `float Width { get; init; }`
- `void Deconstruct(out float Width, out LineCap Cap, out LineJoin Join, out float MiterLimit)`
